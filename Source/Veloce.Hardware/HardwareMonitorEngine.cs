using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Veloce.Core.Logging;
using Veloce.Native;

namespace Veloce.Hardware;

public class HardwareMonitorEngine : IDisposable
{
    private readonly Timer _timer;
    private readonly object _timerGate = new(), _counterDisposeGate = new();
    private bool _primeSampling, _hasCpuBaseline, _useNativeCpu, _isInitialized;
    private volatile bool _disposed, _isRunning, _foregroundGameActive;
    private PerformanceCounter? _cpuCounter, _cpuPerformanceCounter;
    private GpuEngineCounters? _gpuCounters;
    private long _prevIdleTime, _prevKernelTime, _prevUserTime, _gpuLastRead;
    private int _sampling, _gpuReads, _intervalMs = 1000;
    private IReadOnlyDictionary<string, double> _gpuUsageByAdapter = new Dictionary<string, double>();
    private string _cachedCpuName = "Scanning...", _cachedGpuName = "Scanning...";
    private double _reportedCpuSpeedGhz;
    private double? _cachedVramTotalGb;

    public bool ForegroundGameActive { get => _foregroundGameActive; set => _foregroundGameActive = value; }
    public HardwareTelemetryData LatestData { get; private set; } = new();
    public event Action<HardwareTelemetryData>? TelemetryUpdated;

    public HardwareMonitorEngine() => _timer = new Timer(OnTimerTick, null, Timeout.Infinite, Timeout.Infinite);

    public void SetSamplingEnabled(bool enabled, int intervalMs = 1000)
    {
        lock (_timerGate)
        {
            if (_disposed) return;
            intervalMs = Math.Max(500, intervalMs);
            if (_isRunning == enabled && (!enabled || _intervalMs == intervalMs)) return;
            int due = _isRunning ? intervalMs : 0;
            if (!_isRunning && enabled) _primeSampling = true;
            _isRunning = enabled;
            _intervalMs = intervalMs;
            _timer.Change(enabled ? due : Timeout.Infinite, enabled ? intervalMs : Timeout.Infinite);
        }
    }

    private void InitializeStaticInfo()
    {
        try
        {
            using var proc = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            _cachedCpuName = (proc?.GetValue("ProcessorNameString") as string)?.Trim() ?? "Processor";
            if (proc?.GetValue("~MHz") is int mhz && mhz > 0) _reportedCpuSpeedGhz = mhz / 1000d;
        }
        catch { _cachedCpuName = "Intel/AMD Processor"; }

        try
        {
            var adapters = DxgiAdapterInfo.Enumerate().Where(i => !i.IsSoftware).ToArray();
            if (adapters.Length == 1) { _cachedGpuName = adapters[0].Name; _cachedVramTotalGb = adapters[0].DedicatedVideoMemoryBytes / (1024d * 1024 * 1024); }
            else _cachedGpuName = adapters.Length > 1 ? "Multiple GPU adapters" : "GPU adapter unavailable";
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        { _cachedGpuName = "DirectX Graphics Adapter"; }
    }

    private void InitializeCounters()
    {
        DisposeCounters();
        try { _cpuPerformanceCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total"); _cpuPerformanceCounter.NextValue(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or PlatformNotSupportedException)
        { _cpuPerformanceCounter?.Dispose(); _cpuPerformanceCounter = null; }

        _useNativeCpu = NativeMethods.GetActiveProcessorGroupCount() == 1;
        if (!_useNativeCpu)
        {
            try { _cpuCounter = new PerformanceCounter("Processor Information", "% Processor Time", "_Total"); _cpuCounter.NextValue(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or PlatformNotSupportedException)
            { _cpuCounter?.Dispose(); _cpuCounter = null; }
        }
        try { _gpuCounters = GpuEngineCounters.Open(); }
        catch (Exception ex) { Logger.Warning($"GPU engine counters unavailable: {ex.Message}", "HardwareMonitor"); _gpuCounters = null; }
    }

    public static IReadOnlyDictionary<string, double> AggregateGpuEngines(IEnumerable<(string Instance, double Usage)> samples)
    {
        var totalsByEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (instance, usage) in samples)
        {
            int adapter = instance.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
            int type = instance.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
            if (adapter < 0 || type <= adapter || !double.IsFinite(usage) || usage < 0) continue;
            var engine = instance[adapter..type];
            if (!engine.Contains("_eng_", StringComparison.OrdinalIgnoreCase)) continue;
            totalsByEngine[engine] = totalsByEngine.GetValueOrDefault(engine) + usage;
        }
        var utilization = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (engine, usage) in totalsByEngine)
        {
            var adapter = engine[..engine.IndexOf("_eng_", StringComparison.OrdinalIgnoreCase)];
            utilization[adapter] = Math.Max(utilization.GetValueOrDefault(adapter), Math.Min(100, usage));
        }
        return utilization;
    }

    private double? ReadCpuUsage()
    {
        if (_cpuCounter != null)
        {
            try { return Math.Clamp(Math.Round(_cpuCounter.NextValue(), 1), 0, 100); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { return null; }
        }
        if (!_useNativeCpu || !NativeMethods.GetSystemTimes(out long idle, out long kernel, out long user)) return null;
        double? util = _hasCpuBaseline ? CalculateCpuUsage(idle - _prevIdleTime, kernel - _prevKernelTime, user - _prevUserTime) : null;
        (_hasCpuBaseline, _prevIdleTime, _prevKernelTime, _prevUserTime) = (true, idle, kernel, user);
        return util;
    }

    public static double? CalculateCpuUsage(long idle, long kernel, long user)
    {
        long total = kernel + user;
        return total <= 0 || idle < 0 || kernel < idle || user < 0 ? null : Math.Round(100.0 * (total - idle) / total, 1);
    }

    private void OnTimerTick(object? state)
    {
        if (_disposed || !_isRunning || Interlocked.Exchange(ref _sampling, 1) != 0) return;
        try
        {
            bool priming = false;
            lock (_timerGate)
            {
                if (_disposed || !_isRunning) return;
                if (_primeSampling)
                {
                    _primeSampling = false;
                    priming = true;
                    _timer.Change(1000, _intervalMs);
                    _hasCpuBaseline = false; _gpuLastRead = 0; _gpuReads = 0;
                }
            }
            if (!_isInitialized) { InitializeStaticInfo(); InitializeCounters(); _isInitialized = true; }
            if (_disposed) return;

            if (priming)
            {
                _ = ReadCpuUsage();
                if (!_disposed && _gpuCounters != null)
                {
                    _gpuLastRead = Stopwatch.GetTimestamp();
                    _gpuReads++;
                    _gpuUsageByAdapter = AggregateGpuEngines(_gpuCounters.Read());
                }
                return;
            }

            const double Gb = 1024d * 1024 * 1024;
            var data = new HardwareTelemetryData
            {
                Timestamp = DateTime.UtcNow, CpuSpeedGhz = ReadEffectiveCpuClock(), GpuVramTotalGb = _cachedVramTotalGb,
                CpuName = string.IsNullOrEmpty(_cachedCpuName) ? "Processor" : _cachedCpuName,
                GpuName = string.IsNullOrEmpty(_cachedGpuName) ? "GPU Adapter" : _cachedGpuName
            };
            if (ReadCpuUsage() is { } cpu) (data.IsCpuSupported, data.CpuUsagePercent) = (true, cpu);

            var mem = new NativeMethods.MEMORYSTATUSEX();
            if (NativeMethods.GlobalMemoryStatusEx(mem))
            {
                data.RamTotalGb = Math.Round(mem.ullTotalPhys / Gb, 1);
                data.RamAvailGb = Math.Round(mem.ullAvailPhys / Gb, 1);
                double usedBytes = mem.ullTotalPhys >= mem.ullAvailPhys ? mem.ullTotalPhys - mem.ullAvailPhys : 0;
                data.RamUsedGb = Math.Round(usedBytes / Gb, 1);
                data.RamUsagePercent = Math.Clamp(mem.dwMemoryLoad, 0, 100);
                data.RamPageFileTotalGb = Math.Round(mem.ullTotalPageFile / Gb, 1);
                data.RamPageFileAvailGb = Math.Round(mem.ullAvailPageFile / Gb, 1);
            }
            if (ForegroundGameActive && NativeMethods.GetPerformanceInfo(out var pi, (uint)Marshal.SizeOf<NativeMethods.PerformanceInformation>()))
            { data.CommitUsedGb = (double)pi.CommitTotal * pi.PageSize / Gb; data.CommitLimitGb = (double)pi.CommitLimit * pi.PageSize / Gb; }
            if (ForegroundGameActive && NativeMethods.GetSystemPowerStatus(out var pwr) && pwr.AcLineStatus <= 1)
                data.OnBattery = pwr.AcLineStatus == 0;

            if (!_disposed && _gpuCounters != null && (_gpuReads < 2 || ForegroundGameActive || Stopwatch.GetElapsedTime(_gpuLastRead) >= TimeSpan.FromSeconds(9)))
            { _gpuLastRead = Stopwatch.GetTimestamp(); _gpuReads++; _gpuUsageByAdapter = AggregateGpuEngines(_gpuCounters.Read()); }
            data.GpuUsageByAdapter = _gpuUsageByAdapter;
            data.IsGpuSupported = data.GpuUsageByAdapter.Count > 0;
            if (data.IsGpuSupported) data.GpuUsagePercent = Math.Round(data.GpuUsageByAdapter.Values.Max(), 1);

            LatestData = data;
            if (!_disposed) TelemetryUpdated?.Invoke(data);
        }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { Logger.Error($"Hardware monitor tick error: {ex.Message}", "HardwareMonitor"); }
        finally { Volatile.Write(ref _sampling, 0); if (_disposed) DisposeCounters(); }
    }

    private void DisposeCounters()
    {
        lock (_counterDisposeGate)
        {
            Interlocked.Exchange(ref _cpuCounter, null)?.Dispose();
            Interlocked.Exchange(ref _cpuPerformanceCounter, null)?.Dispose();
            Interlocked.Exchange(ref _gpuCounters, null)?.Dispose();
        }
    }

    public void Dispose()
    {
        bool disposeNow;
        lock (_timerGate)
        {
            if (_disposed) return;
            _disposed = true; _isRunning = false;
            try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
            _timer.Dispose();
            disposeNow = Volatile.Read(ref _sampling) == 0;
        }
        if (disposeNow) DisposeCounters();
    }

    private double ReadEffectiveCpuClock()
    {
        if (_cpuPerformanceCounter == null || _reportedCpuSpeedGhz <= 0) return 0;
        try { var pct = _cpuPerformanceCounter.NextValue(); return float.IsFinite(pct) && pct > 0 ? _reportedCpuSpeedGhz * pct / 100d : 0; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { return 0; }
    }
}
