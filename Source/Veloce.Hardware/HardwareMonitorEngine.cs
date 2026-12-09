using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using Microsoft.Win32;
using Veloce.Core.Logging;
using Veloce.Native;

namespace Veloce.Hardware
{
    public class HardwareMonitorEngine : IDisposable
    {
        private readonly Timer _timer;
        private readonly object _timerGate = new();
        private readonly object _counterDisposeGate = new();
        private bool _primeSampling;
        private volatile bool _disposed;

        private PerformanceCounter? _cpuCounter;
        private PerformanceCounter? _cpuPerformanceCounter;
        private GpuEngineCounters? _gpuCounters;
        private long _prevIdleTime;
        private long _prevKernelTime;
        private long _prevUserTime;
        private bool _hasCpuBaseline;
        private bool _useNativeCpu;
        private bool _isInitialized = false;
        private volatile bool _isRunning;
        private int _sampling;
        private long _gpuLastRead;
        private int _gpuReads;
        private IReadOnlyDictionary<string, double> _gpuUsageByAdapter = new Dictionary<string, double>();
        private volatile bool _foregroundGameActive;
        private volatile bool _dashboardVisible;
        private readonly NetworkThroughputCalculator _networkThroughput = new();
        public bool ForegroundGameActive
        {
            get => _foregroundGameActive;
            set => _foregroundGameActive = value;
        }

        /// <summary>
        /// True while the dashboard is the visible view and the window is shown.
        /// Set by the ViewModel (see <c>MainViewModel.UpdateTelemetryDemand</c>);
        /// the engine itself never touches UI state. Commit / battery readings
        /// are collected when either a game is in the foreground or the
        /// dashboard is visible, so the dashboard stays live without a game.
        /// </summary>
        public bool DashboardVisible
        {
            get => _dashboardVisible;
            set => _dashboardVisible = value;
        }

        private int _intervalMs = 1000;

        private string _cachedCpuName = "Scanning...";
        private double _reportedCpuSpeedGhz;
        private string _cachedGpuName = "Scanning...";
        private double? _cachedVramTotalGb;

        public HardwareTelemetryData LatestData { get; private set; } = new();
        public event Action<HardwareTelemetryData>? TelemetryUpdated;

        public HardwareMonitorEngine()
        {
            _timer = new Timer(OnTimerTick, null, Timeout.Infinite, Timeout.Infinite);
        }

        public void SetSamplingEnabled(bool enabled, int intervalMs = 1000)
        {
            lock (_timerGate)
            {
                if (_disposed) return;
                intervalMs = Math.Max(500, intervalMs);
                if (_isRunning == enabled && (!enabled || _intervalMs == intervalMs)) return;
                int dueTime = _isRunning ? intervalMs : 0;
                if (!_isRunning && enabled) _primeSampling = true;
                _isRunning = enabled;
                _intervalMs = intervalMs;
                _timer.Change(enabled ? dueTime : Timeout.Infinite, enabled ? intervalMs : Timeout.Infinite);
            }
        }

        private void InitializeStaticInfo()
        {
            try
            {
                using var processor = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                _cachedCpuName = (processor?.GetValue("ProcessorNameString") as string)?.Trim() ?? "Processor";
                if (processor?.GetValue("~MHz") is int mhz && mhz > 0) _reportedCpuSpeedGhz = mhz / 1000d;
            }
            catch
            {
                _cachedCpuName = "Intel/AMD Processor";
            }

            try
            {
                var adapters = DxgiAdapterInfo.Enumerate().Where(info => !info.IsSoftware).ToArray();
                if (adapters.Length == 1)
                {
                    _cachedGpuName = adapters[0].Name;
                    _cachedVramTotalGb = adapters[0].DedicatedVideoMemoryBytes / (1024d * 1024 * 1024);
                }
                else
                {
                    _cachedGpuName = adapters.Length > 1 ? "Multiple GPU adapters" : "GPU adapter unavailable";
                }
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or DllNotFoundException
                or EntryPointNotFoundException or PlatformNotSupportedException)
            {
                _cachedGpuName = "DirectX Graphics Adapter";
            }
        }

        private void InitializeCounters()
        {
            try
            {
                _cpuPerformanceCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total");
                _cpuPerformanceCounter.NextValue();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                _cpuPerformanceCounter?.Dispose();
                _cpuPerformanceCounter = null;
            }
            // GetSystemTimes covers one processor group. Keep the system-wide counter on larger hosts.
            _useNativeCpu = NativeMethods.GetActiveProcessorGroupCount() == 1;
            if (_useNativeCpu)
            {
                _hasCpuBaseline = NativeMethods.GetSystemTimes(out _prevIdleTime, out _prevKernelTime, out _prevUserTime);
            }
            else
            {
                try
                {
                    _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                    _cpuCounter.NextValue();
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                    or UnauthorizedAccessException)
                {
                    _cpuCounter?.Dispose();
                    _cpuCounter = null;
                }
            }

            _gpuCounters = GpuEngineCounters.Open();
        }

        public static IReadOnlyDictionary<string, double> AggregateGpuEngines(
            IEnumerable<(string Instance, double Usage)> samples)
        {
            var totalsByEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var (instance, usage) in samples)
            {
                int adapter = instance.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                int type = instance.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
                if (adapter < 0 || type <= adapter || !double.IsFinite(usage) || usage < 0) continue;
                var engine = instance[adapter..type];
                if (engine.IndexOf("_eng_", StringComparison.OrdinalIgnoreCase) < 0) continue;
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
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                    or UnauthorizedAccessException) { return null; }
            }
            if (!_useNativeCpu ||
                !NativeMethods.GetSystemTimes(out long idle, out long kernel, out long user))
                return null;

            double? utilization = _hasCpuBaseline
                ? CalculateCpuUsage(idle - _prevIdleTime, kernel - _prevKernelTime, user - _prevUserTime)
                : null;
            _hasCpuBaseline = true;
            _prevIdleTime = idle;
            _prevKernelTime = kernel;
            _prevUserTime = user;
            return utilization;
        }

        public static double? CalculateCpuUsage(long idle, long kernel, long user)
        {
            long total = kernel + user;
            if (total <= 0 || idle < 0 || kernel < idle || user < 0) return null;
            return Math.Round(100.0 * (total - idle) / total, 1);
        }

        internal static string GetSystemDriveRoot()
        {
            try
            {
                var root = Path.GetPathRoot(Environment.SystemDirectory);
                return string.IsNullOrEmpty(root) ? @"C:\" : root;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                return @"C:\";
            }
        }

        /// <summary>
        /// Reads free space / usage of the system drive. Never throws: an
        /// unready drive or denied access leaves the defaults (0.0, 0.0).
        /// </summary>
        internal static (double FreeGb, double UsagePercent) ReadSystemDrive(string root)
        {
            try
            {
                var drive = new DriveInfo(root);
                if (!drive.IsReady || drive.TotalSize <= 0) return (0.0, 0.0);
                double freeGb = Math.Round(drive.AvailableFreeSpace / 1e9, 1);
                double usagePercent = Math.Round(
                    100.0 * (1.0 - drive.AvailableFreeSpace / (double)drive.TotalSize), 1);
                return (freeGb, Math.Clamp(usagePercent, 0, 100));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                return (0.0, 0.0);
            }
        }

        /// <summary>
        /// Snapshots IPv4 byte counters of up, non-loopback, non-tunnel
        /// interfaces. One interface failing never blocks the others.
        /// </summary>
        internal static IReadOnlyDictionary<string, (long BytesReceived, long BytesSent)> ReadNetworkCounters()
        {
            var counters = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;
                try
                {
                    var stats = adapter.GetIPv4Statistics();
                    counters[adapter.Id] = (stats.BytesReceived, stats.BytesSent);
                }
                catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException
                    or PlatformNotSupportedException)
                {
                    // A single NIC failing must not block the whole collection.
                }
            }
            return counters;
        }

        private void OnTimerTick(object? state)
        {
            if (_disposed || !_isRunning || Interlocked.Exchange(ref _sampling, 1) != 0) return;

            try
            {
                lock (_timerGate)
                {
                    if (_disposed || !_isRunning) return;
                    if (_primeSampling)
                    {
                        _primeSampling = false;
                        _timer.Change(1000, _intervalMs);
                        _hasCpuBaseline = false;
                        _gpuLastRead = 0;
                        _gpuReads = 0;
                    }
                }

                if (!_isInitialized)
                {
                    InitializeStaticInfo();
                    InitializeCounters();
                    _isInitialized = true;
                }

                if (_disposed) return;

                var data = new HardwareTelemetryData
                {
                    Timestamp = DateTime.Now,
                    CpuName = string.IsNullOrEmpty(_cachedCpuName) ? "Processor" : _cachedCpuName,
                    CpuSpeedGhz = ReadEffectiveCpuClock(),
                    IsGpuSupported = false,
                    GpuName = string.IsNullOrEmpty(_cachedGpuName) ? "GPU Adapter" : _cachedGpuName,
                    GpuVramTotalGb = _cachedVramTotalGb
                };

                var cpuUsage = ReadCpuUsage();
                data.IsCpuSupported = cpuUsage.HasValue;
                if (cpuUsage.HasValue) data.CpuUsagePercent = cpuUsage.Value;

                // 2. RAM Usage
                var memStatus = new NativeMethods.MEMORYSTATUSEX();
                if (NativeMethods.GlobalMemoryStatusEx(memStatus))
                {
                    double totalGb = Math.Round((double)memStatus.ullTotalPhys / (1024 * 1024 * 1024), 1);
                    double availGb = Math.Round((double)memStatus.ullAvailPhys / (1024 * 1024 * 1024), 1);
                    double usedGb = Math.Round(totalGb - availGb, 1);
                    double usagePercent = memStatus.dwMemoryLoad;

                    data.RamTotalGb = totalGb;
                    data.RamAvailGb = availGb;
                    data.RamUsedGb = usedGb;
                    data.RamUsagePercent = Math.Clamp(usagePercent, 0, 100);
                    data.RamPageFileTotalGb = Math.Round((double)memStatus.ullTotalPageFile / (1024 * 1024 * 1024), 1);
                    data.RamPageFileAvailGb = Math.Round((double)memStatus.ullAvailPageFile / (1024 * 1024 * 1024), 1);
                }

                if ((ForegroundGameActive || DashboardVisible) && NativeMethods.GetPerformanceInfo(out var memory,
                    (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.PerformanceInformation>()))
                {
                    data.CommitUsedGb = (double)memory.CommitTotal * memory.PageSize / (1024d * 1024 * 1024);
                    data.CommitLimitGb = (double)memory.CommitLimit * memory.PageSize / (1024d * 1024 * 1024);
                }
                if ((ForegroundGameActive || DashboardVisible) && NativeMethods.GetSystemPowerStatus(out var power) && power.AcLineStatus <= 1)
                    data.OnBattery = power.AcLineStatus == 0;

                // Disk (lightweight DriveInfo read on the existing polling cycle)
                // and network throughput (per-interface baselines, no WMI).
                var (freeGb, diskUsagePercent) = ReadSystemDrive(GetSystemDriveRoot());
                data.SystemDriveFreeGb = freeGb;
                data.SystemDriveUsagePercent = diskUsagePercent;
                var (downloadMbps, uploadMbps) = _networkThroughput.Update(ReadNetworkCounters());
                data.NetworkDownloadMbps = downloadMbps;
                data.NetworkUploadMbps = uploadMbps;

                if (!_disposed && _gpuCounters != null && (_gpuReads < 2 || ForegroundGameActive ||
                    Stopwatch.GetElapsedTime(_gpuLastRead) >= TimeSpan.FromSeconds(9)))
                {
                    _gpuLastRead = Stopwatch.GetTimestamp();
                    _gpuReads++;
                    _gpuUsageByAdapter = AggregateGpuEngines(_gpuCounters.Read());
                }
                data.GpuUsageByAdapter = _gpuUsageByAdapter;
                data.IsGpuSupported = data.GpuUsageByAdapter.Count > 0;
                if (data.IsGpuSupported)
                    data.GpuUsagePercent = Math.Round(data.GpuUsageByAdapter.Values.Max(), 1);

                LatestData = data;
                if (!_disposed)
                    TelemetryUpdated?.Invoke(data);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                Logger.Error($"Hardware monitor tick error: {ex.Message}", "HardwareMonitor");
            }
            finally
            {
                Volatile.Write(ref _sampling, 0);
                if (_disposed)
                    DisposeCounters();
            }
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
            bool disposeCountersNow;
            lock (_timerGate)
            {
                if (_disposed) return;
                _disposed = true;
                _isRunning = false;
                try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                _timer.Dispose();
                disposeCountersNow = Volatile.Read(ref _sampling) == 0;
            }
            if (disposeCountersNow)
                DisposeCounters();
        }

        private double ReadEffectiveCpuClock()
        {
            if (_cpuPerformanceCounter == null || _reportedCpuSpeedGhz <= 0) return 0;
            try
            {
                var percent = _cpuPerformanceCounter.NextValue();
                return float.IsFinite(percent) && percent > 0 ? _reportedCpuSpeedGhz * percent / 100d : 0;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                return 0;
            }
        }
    }
}
