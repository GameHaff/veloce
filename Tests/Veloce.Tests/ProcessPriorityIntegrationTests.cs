using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Veloce.Optimization.Optimizers;
using Xunit;

namespace Veloce.Tests;

public class ProcessPriorityIntegrationTests
{
    [Fact]
    public void AccessDeniedIsSkippableOnlyBeforeTheChangeWasJournaled()
    {
        var denied = new System.ComponentModel.Win32Exception(5);
        Assert.True(ProcessPriorityOptimizer.IsAccessDeniedBeforeWrite(denied, journaled: false));
        Assert.False(ProcessPriorityOptimizer.IsAccessDeniedBeforeWrite(denied, journaled: true));
        Assert.False(ProcessPriorityOptimizer.IsAccessDeniedBeforeWrite(new System.ComponentModel.Win32Exception(6), journaled: false));
    }

    [WindowsHostIntegrationFact("mutations")]
    public async Task ProcessPriority_ElevateAndRestore_VerifiesActualPriorityClass()
    {
        var directory = Path.Combine(Path.GetTempPath(), "veloce-priority-" + Guid.NewGuid().ToString("N"));
        var info = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add("Start-Sleep -Seconds 60");

        using var target = Process.Start(info)!;
        try
        {
            target.PriorityClass = ProcessPriorityClass.Normal;
            var baseline = target.PriorityClass;
            Assert.Equal(ProcessPriorityClass.Normal, baseline);
            var optimizer = new ProcessPriorityOptimizer();
            var store = new SnapshotEngine(directory);
            var snapshot = store.CreateSnapshot("Priority fixture", target.ProcessName, PerformanceProfileType.Gaming);
            snapshot.RequestedProfile = new GameProfile { Priority = ProcessPriorityLevel.AboveNormal };
            var applied = await optimizer.ApplyAsync(snapshot, PerformanceProfileType.Gaming, target);
            Assert.Equal(OptimizerStatus.Success, applied.Status);
            target.Refresh();
            Assert.Equal(ProcessPriorityClass.AboveNormal, target.PriorityClass);

            var journal = store.GetSnapshot(snapshot.Id)!;
            Assert.Equal("Normal", Assert.Single(journal.Items).BeforeValue);
            target.PriorityClass = ProcessPriorityClass.BelowNormal;
            var engine = new BoostEngine(store, [optimizer]);
            var conflict = await engine.RestoreWithResultAsync(journal);
            Assert.False(conflict.SettingsRestored);
            Assert.Equal("Below Normal", Assert.Single(journal.Items).RestoreConflictValue);
            target.Refresh();
            Assert.Equal(ProcessPriorityClass.BelowNormal, target.PriorityClass);

            var restored = await engine.ResolveRestoreConflictAsync(journal, 0, "Below Normal", keepCurrentValue: false);
            Assert.NotNull(restored);
            Assert.True(restored.SettingsRestored);
            Assert.True(restored.Saved);
            target.Refresh();
            Assert.Equal(baseline, target.PriorityClass);
        }
        finally
        {
            if (!target.HasExited) target.Kill();
            await target.WaitForExitAsync();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
