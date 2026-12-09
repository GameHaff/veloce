using System;
using Veloce.Hardware;
using Xunit;

namespace Veloce.Tests;

public sealed class HardwareTelemetryTests
{
    [Fact]
    public void ReadSystemDriveReturnsZeroForInvalidRoot()
    {
        Assert.Equal((0.0, 0.0), HardwareMonitorEngine.ReadSystemDrive(string.Empty));
        Assert.Equal((0.0, 0.0), HardwareMonitorEngine.ReadSystemDrive("not-a-drive"));
    }

    [Fact]
    public void GetSystemDriveRootReturnsARootedPath()
    {
        var root = HardwareMonitorEngine.GetSystemDriveRoot();

        Assert.False(string.IsNullOrEmpty(root));
        Assert.True(root.EndsWith("\\") || root.EndsWith("/"), $"Unexpected drive root '{root}'");
    }

    [Fact]
    public void ReadSystemDriveNeverThrowsAndStaysInRange()
    {
        var (freeGb, usagePercent) = HardwareMonitorEngine.ReadSystemDrive(
            HardwareMonitorEngine.GetSystemDriveRoot());

        Assert.True(freeGb >= 0.0);
        Assert.InRange(usagePercent, 0.0, 100.0);
    }

    [Fact]
    public void DashboardVisibleDefaultsToFalseAndIsSettable()
    {
        using var engine = new HardwareMonitorEngine();

        Assert.False(engine.DashboardVisible);
        engine.DashboardVisible = true;
        Assert.True(engine.DashboardVisible);
        engine.DashboardVisible = false;
        Assert.False(engine.DashboardVisible);
    }

    [Fact]
    public void TelemetryDataDefaultsNewPropertiesToZero()
    {
        var data = new HardwareTelemetryData();

        Assert.Equal(0.0, data.SystemDriveFreeGb);
        Assert.Equal(0.0, data.SystemDriveUsagePercent);
        Assert.Equal(0.0, data.NetworkDownloadMbps);
        Assert.Equal(0.0, data.NetworkUploadMbps);
    }
}
