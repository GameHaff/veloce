using System;
using System.Collections.Generic;

namespace Veloce.Hardware
{
    public class HardwareTelemetryData
    {
        public DateTime Timestamp { get; set; } = DateTime.Now;

        // CPU
        public string CpuName { get; set; } = "CPU";
        public double CpuUsagePercent { get; set; }
        public bool IsCpuSupported { get; set; }
        public int CpuCores { get; set; } = Environment.ProcessorCount;
        public int CpuLogicalProcessors { get; set; } = Environment.ProcessorCount;
        public double CpuSpeedGhz { get; set; }

        // RAM
        public double RamTotalGb { get; set; }
        public double RamUsedGb { get; set; }
        public double RamAvailGb { get; set; }
        public double RamUsagePercent { get; set; }
        public double RamPageFileTotalGb { get; set; }
        public double RamPageFileAvailGb { get; set; }
        public double? CommitUsedGb { get; set; }
        public double? CommitLimitGb { get; set; }
        public bool? OnBattery { get; set; }

        // Disk
        public double SystemDriveFreeGb { get; set; }
        public double SystemDriveUsagePercent { get; set; }

        // Network
        public double NetworkDownloadMbps { get; set; }
        public double NetworkUploadMbps { get; set; }

        // GPU
        public string GpuName { get; set; } = "GPU";
        public double GpuUsagePercent { get; set; }
        public double? GpuVramTotalGb { get; set; }
        public double GpuVramUsedGb { get; set; }
        public double GpuTempCelsius { get; set; }
        public bool IsGpuSupported { get; set; }
        public IReadOnlyDictionary<string, double> GpuUsageByAdapter { get; set; } = new Dictionary<string, double>();
    }
}
