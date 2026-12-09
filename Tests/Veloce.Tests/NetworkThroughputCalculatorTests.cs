using System;
using System.Collections.Generic;
using Veloce.Hardware;
using Xunit;

namespace Veloce.Tests;

public sealed class NetworkThroughputCalculatorTests
{
    private static (NetworkThroughputCalculator Calculator, Func<int, DateTime> Advance) CreateCalculator()
    {
        var now = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        var calculator = new NetworkThroughputCalculator(() => now);
        return (calculator, seconds => now = now.AddSeconds(seconds));
    }

    private static Dictionary<string, (long, long)> Snapshot(params (string Id, long Received, long Sent)[] interfaces)
    {
        var snapshot = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
        foreach (var (id, received, sent) in interfaces)
            snapshot[id] = (received, sent);
        return snapshot;
    }

    [Fact]
    public void FirstSampleAlwaysReportsZero()
    {
        var (calculator, _) = CreateCalculator();

        var (download, upload) = calculator.Update(Snapshot(("nic-a", 1_000_000, 500_000)));

        Assert.Equal(0.0, download);
        Assert.Equal(0.0, upload);
    }

    [Fact]
    public void CalculatesMbpsFromPerInterfaceDeltas()
    {
        var (calculator, advance) = CreateCalculator();
        calculator.Update(Snapshot(("nic-a", 1_000, 2_000)));
        advance(1);

        // 125,000 bytes in 1s -> 125,000 * 8 / 1,000,000 = 1.0 Mbps down,
        // 62,500 bytes in 1s -> 0.5 Mbps up.
        var (download, upload) = calculator.Update(Snapshot(("nic-a", 126_000, 64_500)));

        Assert.Equal(1.0, download);
        Assert.Equal(0.5, upload);
    }

    [Fact]
    public void NewlyAppearingNicContributesNothingOnItsFirstTick()
    {
        var (calculator, advance) = CreateCalculator();
        calculator.Update(Snapshot(("nic-a", 1_000, 2_000)));
        advance(1);

        var (download, upload) = calculator.Update(Snapshot(
            ("nic-a", 126_000, 64_500),
            ("nic-b", 999_999, 999_999)));

        Assert.Equal(1.0, download);
        Assert.Equal(0.5, upload);

        // On the next tick the new NIC's delta is counted.
        advance(1);
        (download, upload) = calculator.Update(Snapshot(
            ("nic-a", 126_000, 64_500),
            ("nic-b", 1_124_999, 999_999)));

        Assert.Equal(1.0, download);
        Assert.Equal(0.0, upload);
    }

    [Fact]
    public void RemovedNicDoesNotSpikeTheResult()
    {
        var (calculator, advance) = CreateCalculator();
        calculator.Update(Snapshot(("nic-a", 1_000, 2_000), ("nic-b", 500_000, 500_000)));
        advance(1);

        var (download, upload) = calculator.Update(Snapshot(("nic-a", 126_000, 64_500)));

        Assert.Equal(1.0, download);
        Assert.Equal(0.5, upload);
    }

    [Fact]
    public void CounterResetIsClampedToZero()
    {
        var (calculator, advance) = CreateCalculator();
        calculator.Update(Snapshot(("nic-a", 1_000_000, 1_000_000)));
        advance(1);

        // Reconnect / counter reset: counters went backwards.
        var (download, upload) = calculator.Update(Snapshot(("nic-a", 10, 20)));

        Assert.Equal(0.0, download);
        Assert.Equal(0.0, upload);
    }

    [Fact]
    public void ExtremelyShortElapsedTimeNeverDividesByZero()
    {
        // Clock advances by less than the 1ms floor: no division, baselines
        // move forward, and the huge counter jump is discarded.
        var fixedTime = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        var calculator = new NetworkThroughputCalculator(() => fixedTime.AddMilliseconds(0.5));
        calculator.Update(Snapshot(("nic-a", 1_000, 2_000)));
        var (download, upload) = calculator.Update(Snapshot(("nic-a", 1_000_000_000, 1_000_000_000)));

        Assert.Equal(0.0, download);
        Assert.Equal(0.0, upload);
    }

    [Fact]
    public void EmptySnapshotIsHandled()
    {
        var (calculator, advance) = CreateCalculator();
        Assert.Equal((0.0, 0.0), calculator.Update(new Dictionary<string, (long, long)>()));
        advance(1);
        Assert.Equal((0.0, 0.0), calculator.Update(new Dictionary<string, (long, long)>()));
    }
}
