using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization.Optimizers;
using Xunit;

namespace Veloce.Tests
{
    public class ProcessIdentityTests : IsolatedTest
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
            var backend = new FakeProcessPriorityBackend();
            var p = backend.Target;
            var snap = CreateProcessSnapshot(p.Id, p.StartTime!.Value.AddSeconds(10), p.ExecutablePath);
            var opt = new ProcessPriorityOptimizer(backend);

            var result = await opt.RestoreAsync(snap);

            Assert.Equal(OptimizerStatus.Failed, result.Status);
            Assert.Equal(0, backend.SetCalls);
            Assert.Contains("start time mismatch", result.Message);
        }

        [Fact]
        public async Task Restore_DifferentExecutablePath_Rejected()
        {
            var backend = new FakeProcessPriorityBackend();
            var p = backend.Target;
            var snap = CreateProcessSnapshot(p.Id, p.StartTime, @"C:\Fake\Path.exe");
            var opt = new ProcessPriorityOptimizer(backend);

            var result = await opt.RestoreAsync(snap);

            Assert.Equal(OptimizerStatus.Failed, result.Status);
            Assert.Equal(0, backend.SetCalls);
            Assert.Contains("executable path mismatch", result.Message);
        }

        [Fact]
        public async Task Restore_MissingStartTime_Rejected()
        {
            var backend = new FakeProcessPriorityBackend();
            var p = backend.Target;
            var snap = CreateProcessSnapshot(p.Id, null, p.ExecutablePath);
            var opt = new ProcessPriorityOptimizer(backend);

            var result = await opt.RestoreAsync(snap);

            Assert.Equal(OptimizerStatus.Failed, result.Status);
            Assert.Equal(0, backend.SetCalls);
            Assert.Contains("Missing target start time", result.Message);
        }
        
        [Fact]
        public async Task Restore_SameProcessIdentity_Restores()
        {
            var backend = new FakeProcessPriorityBackend();
            var p = backend.Target;
            var snap = CreateProcessSnapshot(p.Id, p.StartTime, p.ExecutablePath);
            var opt = new ProcessPriorityOptimizer(backend);

            var result = await opt.RestoreAsync(snap);

            Assert.Equal(OptimizerStatus.Success, result.Status);
            Assert.Equal(1, backend.SetCalls);
            Assert.Equal(Veloce.Native.NativeMethods.NORMAL_PRIORITY_CLASS, backend.Priority);
            Assert.DoesNotContain("mismatch", result.Message);
            Assert.DoesNotContain("Missing", result.Message);
        }
        [Fact]
        public async Task Restore_PidNotFound_ReturnsSkipped()
        {
            var backend = new FakeProcessPriorityBackend();
            var p = backend.Target;
            // Fake backend deterministically rejects this PID.
            var snap = CreateProcessSnapshot(999999, p.StartTime, p.ExecutablePath);
            var opt = new ProcessPriorityOptimizer(backend);

            var result = await opt.RestoreAsync(snap);

            Assert.Equal(OptimizerStatus.Skipped, result.Status);
            Assert.Equal(0, backend.SetCalls);
            Assert.Contains("Process ID not found", result.Message);
        }

        [Fact]
        public async Task Restore_ProcessExited_ReturnsSkipped()
        {
            var backend = new FakeProcessPriorityBackend();
            var p = backend.Target;
            var snap = CreateProcessSnapshot(p.Id, p.StartTime, p.ExecutablePath);
            backend.ProcessExists = false; // Exited process is no longer in the process table.

            var opt = new ProcessPriorityOptimizer(backend);

            var result = await opt.RestoreAsync(snap);

            Assert.Equal(OptimizerStatus.Skipped, result.Status);
            Assert.Equal(0, backend.SetCalls);
            Assert.Contains("naturally exited", result.Message);
        }
        [Fact]
        public async Task Restore_TargetStillPresentButExited_ReturnsSkippedWithoutMutation()
        {
            var backend = new FakeProcessPriorityBackend();
            var target = backend.Target;
            target.HasExited = true;
            var snapshot = CreateProcessSnapshot(target.Id, target.StartTime, target.ExecutablePath);
            var result = await new ProcessPriorityOptimizer(backend).RestoreAsync(snapshot);
            Assert.Equal(OptimizerStatus.Skipped, result.Status);
            Assert.Equal("Process has already exited naturally.", result.Message);
            Assert.Equal(0, backend.SetCalls);
            Assert.True(target.Disposed);
        }
    }
}
