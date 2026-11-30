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
        private bool _hasCpuBaseline;
        private bool _useNativeCpu;
        private bool _isInitialized = false;
        private volatile bool _isRunning;
        private int _sampling;
        private long _gpuLastRead;
        private IReadOnlyDictionary<string, double> _gpuUsageByAdapter = new Dictionary<string, double>();
        private volatile bool _foregroundGameActive;
        private int _intervalMs = 1000;
        public bool ForegroundGameActive
        {
            get => _foregroundGameActive;
            set => _foregroundGameActive = value;
        }

        private string _cachedCpuName = "Scanning...";
        private double _reportedCpuSpeedGhz;
        private string _cachedGpuName = "Scanning...";
        private double? _cachedVramTotalGb;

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
            _intervalMs = Math.Max(500, intervalMs);

            if (!_isInitialized)
            {
                Task.Run(async () =>
                {
                    await InitializeAsync();
                    if (_isRunning) _timer.Change(0, _intervalMs);
                });
            }
            else
            {
                _timer.Change(0, _intervalMs);
            }
        }

        public void Stop()
        {
            if (!_isRunning) return;
            _isRunning = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        public void SetSamplingEnabled(bool enabled)
        {
            if (enabled) Start(_intervalMs);
            else Stop();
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

                if (ForegroundGameActive && NativeMethods.GetPerformanceInfo(out var memory,
                    (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.PerformanceInformation>()))
                {
                    data.CommitUsedGb = (double)memory.CommitTotal * memory.PageSize / (1024d * 1024 * 1024);
                    data.CommitLimitGb = (double)memory.CommitLimit * memory.PageSize / (1024d * 1024 * 1024);
                }
                if (ForegroundGameActive && NativeMethods.GetSystemPowerStatus(out var power) && power.AcLineStatus <= 1)
                    data.OnBattery = power.AcLineStatus == 0;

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
                    if (data.IsCpuSupported)
                    {
                        _cpuHistory.Add(data.CpuUsagePercent);
                        if (_cpuHistory.Count > MaxHistoryPoints) _cpuHistory.RemoveAt(0);
                    }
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
