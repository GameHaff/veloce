using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Native;

namespace Veloce.Hardware
{
    public class HardwareMonitorEngine : IDisposable
    {
        private readonly Timer _timer;
        private readonly List<double> _cpuHistory = new();
        private readonly List<double> _ramHistory = new();
        private readonly List<double> _gpuHistory = new();
        private const int MaxHistoryPoints = 15;

        private PerformanceCounter? _cpuCounter;
        private List<PerformanceCounter>? _gpuCounters;
        private long _prevIdleTime;
        private long _prevKernelTime;
        private long _prevUserTime;
        private bool _useFallbackCpu = false;
        private bool _isInitialized = false;
        private bool _isRunning = false;
        private int _tickInProgress = 0;
        private int _ticksSinceGpuRefresh = 0;
        private const int GpuCounterRefreshTicks = 10;

        private string _cachedCpuName = "Scanning...";
        private string _cachedGpuName = "Scanning...";
        private double _cachedVramTotalGb = 0;

        public HardwareTelemetryData LatestData { get; private set; } = new();
        public event Action<HardwareTelemetryData>? TelemetryUpdated;

        public HardwareMonitorEngine()
        {
            for (int i = 0; i < MaxHistoryPoints; i++)
            {
                _cpuHistory.Add(0);
                _ramHistory.Add(0);
                _gpuHistory.Add(0);
            }

            _timer = new Timer(OnTimerTick, null, Timeout.Infinite, Timeout.Infinite);
        }

        public async Task InitializeAsync()
        {
            await Task.Run(() =>
            {
                InitializeStaticInfo();
                InitializeCounters();
                _isInitialized = true;
            });
        }

        public void Start(int intervalMs = 1000)
        {
            if (_isRunning) return;
            _isRunning = true;

            if (!_isInitialized)
            {
                Task.Run(async () =>
                {
                    await InitializeAsync();
                    _timer.Change(0, Math.Max(500, intervalMs));
                });
            }
            else
            {
                _timer.Change(0, Math.Max(500, intervalMs));
            }
        }

        public void Stop()
        {
            if (!_isRunning) return;
            _isRunning = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        private void InitializeStaticInfo()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
                foreach (var obj in searcher.Get())
                {
                    _cachedCpuName = obj["Name"]?.ToString()?.Trim() ?? "Processor";
                    break;
                }
            }
            catch
            {
                _cachedCpuName = "Intel/AMD Processor";
            }

            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController");
                foreach (var obj in searcher.Get())
                {
                    string name = obj["Name"]?.ToString()?.Trim() ?? string.Empty;
                    if (!string.IsNullOrEmpty(name) && !name.Contains("Basic", StringComparison.OrdinalIgnoreCase))
                    {
                        _cachedGpuName = name;
                        // Win32_VideoController.AdapterRAM is a 32-bit value (caps at 4 GB); prefer the driver registry value.
                        ulong bytes = QueryDedicatedVramBytes(name);
                        if (bytes == 0 && obj["AdapterRAM"] != null && ulong.TryParse(obj["AdapterRAM"].ToString(), out ulong wmiBytes))
                        {
                            bytes = wmiBytes;
                        }
                        if (bytes > 0)
                        {
                            _cachedVramTotalGb = Math.Round((double)bytes / (1024 * 1024 * 1024), 1);
                        }
                        break;
                    }
                }
            }
            catch
            {
                _cachedGpuName = "DirectX Graphics Adapter";
            }
        }

        private static ulong QueryDedicatedVramBytes(string adapterName)
        {
            try
            {
                using var classKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
                if (classKey == null) return 0;

                foreach (var subName in classKey.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = classKey.OpenSubKey(subName);
                        if (sub == null) continue;
                        string? desc = sub.GetValue("DriverDesc") as string;
                        if (desc == null || !desc.Trim().Equals(adapterName, StringComparison.OrdinalIgnoreCase)) continue;

                        object? val = sub.GetValue("HardwareInformation.qwMemorySize");
                        if (val is long l && l > 0) return (ulong)l;
                        if (val is byte[] b && b.Length >= 8) return BitConverter.ToUInt64(b, 0);
                    }
                    catch { }
                }
            }
            catch { }
            return 0;
        }

        private void InitializeCounters()
        {
            try
            {
                _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                _cpuCounter.NextValue();
            }
            catch
            {
                _useFallbackCpu = true;
                NativeMethods.GetSystemTimes(out _prevIdleTime, out _prevKernelTime, out _prevUserTime);
            }

            RefreshGpuCounters();
        }

        /// <summary>
        /// "GPU Engine" counter instances are per process (pid_XXXX_..._engtype_3D), so the set must be
        /// refreshed periodically or games started after Veloce would never be counted.
        /// </summary>
        private void RefreshGpuCounters()
        {
            try
            {
                var category = new PerformanceCounterCategory("GPU Engine");
                var wanted = category.GetInstanceNames()
                    .Where(n => n.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var current = _gpuCounters ?? new List<PerformanceCounter>();
                var kept = new List<PerformanceCounter>();
                foreach (var c in current)
                {
                    if (wanted.Remove(c.InstanceName)) kept.Add(c);
                    else c.Dispose();
                }

                foreach (var name in wanted)
                {
                    try
                    {
                        var counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", name);
                        counter.NextValue();
                        kept.Add(counter);
                    }
                    catch { }
                }

                _gpuCounters = kept;
            }
            catch
            {
                if (_gpuCounters != null)
                {
                    foreach (var c in _gpuCounters) c.Dispose();
                }
                _gpuCounters = null;
            }
        }

        private void OnTimerTick(object? state)
        {
            if (!_isRunning) return;
            if (Interlocked.Exchange(ref _tickInProgress, 1) == 1) return;

            try
            {
                var data = new HardwareTelemetryData
                {
                    Timestamp = DateTime.Now,
                    CpuName = string.IsNullOrEmpty(_cachedCpuName) ? "Processor" : _cachedCpuName,
                    GpuName = string.IsNullOrEmpty(_cachedGpuName) ? "GPU Adapter" : _cachedGpuName,
                    GpuVramTotalGb = _cachedVramTotalGb
                };

                // 1. CPU Usage
                double cpuUsage = 0;
                if (!_useFallbackCpu && _cpuCounter != null)
                {
                    try
                    {
                        cpuUsage = Math.Round(_cpuCounter.NextValue(), 1);
                    }
                    catch
                    {
                        _useFallbackCpu = true;
                    }
                }

                if (_useFallbackCpu)
                {
                    if (NativeMethods.GetSystemTimes(out long idleTime, out long kernelTime, out long userTime))
                    {
                        long usr = userTime - _prevUserTime;
                        long ker = kernelTime - _prevKernelTime;
                        long idl = idleTime - _prevIdleTime;
                        long sys = (usr + ker);
                        if (sys > 0)
                        {
                            cpuUsage = Math.Round((double)(sys - idl) * 100.0 / sys, 1);
                        }
                        _prevIdleTime = idleTime;
                        _prevKernelTime = kernelTime;
                        _prevUserTime = userTime;
                    }
                }
                cpuUsage = Math.Clamp(cpuUsage, 0, 100);
                data.CpuUsagePercent = cpuUsage;

                // 2. RAM Usage
                var memStatus = new NativeMethods.MEMORYSTATUSEX();
                if (NativeMethods.GlobalMemoryStatusEx(memStatus))
                {
                    double totalGb = Math.Round((double)memStatus.ullTotalPhys / (1024 * 1024 * 1024), 1);
                    double availGb = Math.Round((double)memStatus.ullAvailPhys / (1024 * 1024 * 1024), 1);
                    double usedGb = Math.Round(totalGb - availGb, 1);
                    double usagePercent = Math.Round((usedGb / totalGb) * 100.0, 1);

                    data.RamTotalGb = totalGb;
                    data.RamAvailGb = availGb;
                    data.RamUsedGb = usedGb;
                    data.RamUsagePercent = Math.Clamp(usagePercent, 0, 100);
                    data.RamPageFileTotalGb = Math.Round((double)memStatus.ullTotalPageFile / (1024 * 1024 * 1024), 1);
                    data.RamPageFileAvailGb = Math.Round((double)memStatus.ullAvailPageFile / (1024 * 1024 * 1024), 1);
                }

                // 3. GPU Usage
                if (++_ticksSinceGpuRefresh >= GpuCounterRefreshTicks)
                {
                    _ticksSinceGpuRefresh = 0;
                    RefreshGpuCounters();
                }

                double gpuUsage = 0;
                if (_gpuCounters != null)
                {
                    foreach (var c in _gpuCounters)
                    {
                        try { gpuUsage += c.NextValue(); } catch { }
                    }
                }
                data.GpuUsagePercent = Math.Clamp(Math.Round(gpuUsage, 1), 0, 100);

                // History Queues
                lock (_cpuHistory)
                {
                    _cpuHistory.Add(data.CpuUsagePercent);
                    if (_cpuHistory.Count > MaxHistoryPoints) _cpuHistory.RemoveAt(0);
                    data.CpuHistory = new List<double>(_cpuHistory);

                    _ramHistory.Add(data.RamUsagePercent);
                    if (_ramHistory.Count > MaxHistoryPoints) _ramHistory.RemoveAt(0);
                    data.RamHistory = new List<double>(_ramHistory);

                    _gpuHistory.Add(data.GpuUsagePercent);
                    if (_gpuHistory.Count > MaxHistoryPoints) _gpuHistory.RemoveAt(0);
                    data.GpuHistory = new List<double>(_gpuHistory);
                }

                LatestData = data;
                TelemetryUpdated?.Invoke(data);
            }
            catch (Exception ex)
            {
                Logger.Error($"Hardware monitor tick error: {ex.Message}", "HardwareMonitor");
            }
            finally
            {
                Interlocked.Exchange(ref _tickInProgress, 0);
            }
        }

        public void Dispose()
        {
            Stop();
            _timer?.Dispose();
            _cpuCounter?.Dispose();
            if (_gpuCounters != null)
            {
                foreach (var c in _gpuCounters) c.Dispose();
            }
        }
    }
}
