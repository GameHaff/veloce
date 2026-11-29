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
        private PerformanceCounterCategory? _gpuCategory;
        private Dictionary<string, CounterSample> _previousGpuSamples = new(StringComparer.OrdinalIgnoreCase);
        private long _prevIdleTime;
        private long _prevKernelTime;
        private long _prevUserTime;
        private bool _useFallbackCpu = false;
        private bool _isInitialized = false;
        private volatile bool _isRunning;
        private int _sampling;
        private long _gpuLastRead;
        private IReadOnlyDictionary<string, double> _gpuUsageByAdapter = new Dictionary<string, double>();
        private volatile bool _foregroundGameActive;
        public bool ForegroundGameActive
        {
            get => _foregroundGameActive;
            set => _foregroundGameActive = value;
        }

        private string _cachedCpuName = "Scanning...";
        private double _reportedCpuSpeedGhz;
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
                using var searcher = new ManagementObjectSearcher("SELECT Name, CurrentClockSpeed FROM Win32_Processor");
                foreach (var obj in searcher.Get())
                {
                    _cachedCpuName = obj["Name"]?.ToString()?.Trim() ?? "Processor";
                    if (obj["CurrentClockSpeed"] is uint mhz) _reportedCpuSpeedGhz = mhz / 1000d;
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
                        if (obj["AdapterRAM"] != null && ulong.TryParse(obj["AdapterRAM"].ToString(), out ulong bytes) && bytes > 0)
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

            _gpuCategory = new PerformanceCounterCategory("GPU Engine");
        }

        private IReadOnlyDictionary<string, double> ReadGpuUsage()
        {
            const string counterName = "Utilization Percentage";
            if (_gpuCategory?.ReadCategory()[counterName] is not { } counters)
                return new Dictionary<string, double>();

            var next = new Dictionary<string, CounterSample>(StringComparer.OrdinalIgnoreCase);
            var samples = new List<(string Instance, double Usage)>();
            foreach (InstanceData instance in counters.Values)
            {
                next[instance.InstanceName] = instance.Sample;
                if (_previousGpuSamples.TryGetValue(instance.InstanceName, out var previous) &&
                    previous.CounterType == instance.Sample.CounterType &&
                    instance.Sample.RawValue >= previous.RawValue)
                {
                    samples.Add((instance.InstanceName, CounterSample.Calculate(previous, instance.Sample)));
                }
            }

            _previousGpuSamples = next;
            return AggregateGpuEngines(samples);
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

        private void OnTimerTick(object? state)
        {
            if (!_isRunning || Interlocked.Exchange(ref _sampling, 1) != 0) return;

            try
            {
                var data = new HardwareTelemetryData
                {
                    Timestamp = DateTime.Now,
                    CpuName = string.IsNullOrEmpty(_cachedCpuName) ? "Processor" : _cachedCpuName,
                    CpuSpeedGhz = _reportedCpuSpeedGhz,
                    IsGpuSupported = false,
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

                var gpuInterval = TimeSpan.FromSeconds(ForegroundGameActive ? 1 : 5);
                if (_gpuLastRead == 0 || Stopwatch.GetElapsedTime(_gpuLastRead) >= gpuInterval)
                {
                    _gpuLastRead = Stopwatch.GetTimestamp();
                    try
                    {
                        _gpuUsageByAdapter = ReadGpuUsage();
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
                    {
                        _previousGpuSamples.Clear();
                        _gpuUsageByAdapter = new Dictionary<string, double>();
                    }
                }
                data.GpuUsageByAdapter = _gpuUsageByAdapter;
                data.IsGpuSupported = data.GpuUsageByAdapter.Count > 0;
                if (data.IsGpuSupported)
                    data.GpuUsagePercent = Math.Round(data.GpuUsageByAdapter.Values.Max(), 1);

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
                Volatile.Write(ref _sampling, 0);
            }
        }

        public void Dispose()
        {
            Stop();
            _timer?.Dispose();
            _cpuCounter?.Dispose();
        }
    }
}
