using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization.Optimizers;
using Xunit;

namespace Veloce.Tests
{
    public class ProcessIdentityTests
    {
        private SnapshotRecord CreateProcessSnapshot(int pid, DateTime? startTime, string? exePath)
        {
            var snap = new SnapshotRecord { Id = "test", GameName = "test" };
            snap.Items.Add(new SnapshotItem
            {
                Category = "ProcessPriority",
                TargetProcessId = pid,
                TargetStartTime = startTime,
                TargetExecutablePath = exePath,
                BeforeValue = "Normal",
                IsMutated = true,
                IsRestorable = true
            });
            return snap;
        }

        [Fact]
        public async Task Restore_DifferentStartTime_Rejected()
        {
            var p = Process.GetCurrentProcess();
            var snap = CreateProcessSnapshot(p.Id, p.StartTime.AddSeconds(10), p.MainModule?.FileName);
            var opt = new ProcessPriorityOptimizer();

            var result = await opt.RestoreAsync(snap);

            // The original process is gone (or cannot be verified): nothing is restored and the
            // snapshot must not stay stuck in "recovery required" forever.
            Assert.Equal(OptimizerStatus.Skipped, result.Status);
            Assert.Contains("start time mismatch", result.Message);
        }

        [Fact]
        public async Task Restore_DifferentExecutablePath_Rejected()
        {
            var p = Process.GetCurrentProcess();
            var snap = CreateProcessSnapshot(p.Id, p.StartTime, @"C:\Fake\Path.exe");
            var opt = new ProcessPriorityOptimizer();

            var result = await opt.RestoreAsync(snap);

            // The original process is gone (or cannot be verified): nothing is restored and the
            // snapshot must not stay stuck in "recovery required" forever.
            Assert.Equal(OptimizerStatus.Skipped, result.Status);
            Assert.Contains("executable path mismatch", result.Message);
        }

        [Fact]
        public async Task Restore_MissingStartTime_Rejected()
        {
            var p = Process.GetCurrentProcess();
            var snap = CreateProcessSnapshot(p.Id, null, p.MainModule?.FileName);
            var opt = new ProcessPriorityOptimizer();

            var result = await opt.RestoreAsync(snap);

            // The original process is gone (or cannot be verified): nothing is restored and the
            // snapshot must not stay stuck in "recovery required" forever.
            Assert.Equal(OptimizerStatus.Skipped, result.Status);
            Assert.Contains("Missing target start time", result.Message);
        }
        
        [Fact]
        public async Task Restore_SameProcessIdentity_Restores()
        {
            var p = Process.GetCurrentProcess();
            var snap = CreateProcessSnapshot(p.Id, p.StartTime, p.MainModule?.FileName);
            var opt = new ProcessPriorityOptimizer();

            // Should fail only if test runner doesn't have permissions, 
            // but the identity check should pass! 
            // Let's ensure it doesn't fail on identity.
            var result = await opt.RestoreAsync(snap);

            Assert.DoesNotContain("mismatch", result.Message);
            Assert.DoesNotContain("Missing", result.Message);
        }
        [Fact]
        public async Task Restore_PidNotFound_ReturnsSkipped()
        {
            var p = Process.GetCurrentProcess();
            // 999999 is very unlikely to be a valid PID on Windows
            var snap = CreateProcessSnapshot(999999, p.StartTime, p.MainModule?.FileName);
            var opt = new ProcessPriorityOptimizer();

            var result = await opt.RestoreAsync(snap);

            Assert.Equal(OptimizerStatus.Skipped, result.Status);
            Assert.Contains("Process ID not found", result.Message);
        }

        [Fact]
        public async Task Restore_ProcessExited_ReturnsSkipped()
        {
            // Spawn a dummy process that exits immediately
            var psi = new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true, UseShellExecute = false };
            var p = Process.Start(psi)!;
            
            // Get module name before it exits, though cmd exits extremely fast.
            // A better way is just to pass a dummy string for the snapshot creation,
            // since the optimizer should just fail to find the process ID or realize it exited.
            var snap = CreateProcessSnapshot(p.Id, p.StartTime, @"C:\Windows\System32\cmd.exe");
            
            p.WaitForExit();

            var opt = new ProcessPriorityOptimizer();

            var result = await opt.RestoreAsync(snap);

            Assert.Equal(OptimizerStatus.Skipped, result.Status);
            Assert.Contains("naturally exited", result.Message);
        }
    }
}
