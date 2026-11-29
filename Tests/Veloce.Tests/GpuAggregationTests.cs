using Veloce.Hardware;
using Xunit;

namespace Veloce.Tests;

public sealed class GpuAggregationTests
{
    [Fact]
    public void SumsProcessesOnTheSameEngineAndTakesTheBusiestEnginePerAdapter()
    {
        var utilization = HardwareMonitorEngine.AggregateGpuEngines(new[]
        {
            ("pid_1_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 45d),
            ("pid_2_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 25d),
            ("pid_1_luid_0x0_0x1_phys_0_eng_1_engtype_Copy", 30d),
            ("pid_1_luid_0x0_0x2_phys_0_eng_0_engtype_3D", 40d),
            ("pid_1_luid_0x0_0x2_phys_0_eng_3_engtype_VideoDecode", double.NaN),
        });
        Assert.Equal(2, utilization.Count);
        Assert.Equal(70, utilization["luid_0x0_0x1_phys_0"]);
        Assert.Equal(40, utilization["luid_0x0_0x2_phys_0"]);
    }
}
