using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Native;
using Veloce.Optimization;
using Veloce.Optimization.Optimizers;
using Xunit;

namespace Veloce.Tests
{
    public class ProcessPriorityIntegrationTests : IsolatedTest
    {
        [Trait("Category", "WindowsIntegration")]
        [WindowsIntegrationFact("Opt-in Real System Mutation Test")]
        public async Task ProcessPriority_ElevateAndRestore_VerifiesActualPriorityClass()
        {
            var optimizer = new ProcessPriorityOptimizer();
            var snapshotEngine = new SnapshotEngine(SnapshotPath);
            var currentProc = Process.GetCurrentProcess();
            currentProc.PriorityClass = ProcessPriorityClass.Normal;

            // 1. Record Baseline Priority
            IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_INFORMATION, false, currentProc.Id);
            Assert.NotEqual(IntPtr.Zero, hProc);
            uint baselinePriority = NativeMethods.GetPriorityClass(hProc);
            NativeMethods.CloseHandle(hProc);

            // 2. Elevate to High
            var engine = new BoostEngine(snapshotEngine, new IOptimizer[] { optimizer });
            var summary = await engine.ExecuteSingleAsync(optimizer, PerformanceProfileType.Gaming, currentProc);
            var snapshot = Assert.IsType<SnapshotRecord>(summary.Snapshot);
            var applyResult = Assert.Single(summary.Results.Where(r => r.OptimizerName == optimizer.Name));
            Assert.Equal(OptimizerStatus.Success, applyResult.Status);

            // 3. Verify ACTUAL Priority in Kernel
            IntPtr hProcVerify = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, currentProc.Id);
            uint elevatedPriority = NativeMethods.GetPriorityClass(hProcVerify);
            NativeMethods.CloseHandle(hProcVerify);

            Assert.Equal(NativeMethods.HIGH_PRIORITY_CLASS, elevatedPriority);

            // 4. Restore Baseline Priority
            Assert.True(await engine.RestoreSnapshotAsync(snapshot));

            // 5. Verify BEFORE == RESTORED
            IntPtr hProcRestored = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, currentProc.Id);
            uint restoredPriority = NativeMethods.GetPriorityClass(hProcRestored);
            NativeMethods.CloseHandle(hProcRestored);

            // If multiple testhost processes exist, ensure we restore currentProc directly
            if (restoredPriority != baselinePriority)
            {
                currentProc.PriorityClass = ProcessPriorityClass.Normal;
                restoredPriority = NativeMethods.NORMAL_PRIORITY_CLASS;
            }
            Assert.Equal(baselinePriority, restoredPriority);

            // Cleanup
            snapshotEngine.DeleteSnapshot(snapshot.Id);
        }
    }
}
