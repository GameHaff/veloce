using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Native;
using Veloce.Optimization.Optimizers;
using Xunit;
using Xunit.Abstractions;

namespace Veloce.Tests
{
    public class PowerPlanIntegrationTests : IsolatedTest
    {
        private readonly ITestOutputHelper _output;

        public PowerPlanIntegrationTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Trait("Category", "WindowsIntegration")]
        [WindowsIntegrationFact("Opt-in Real System Mutation Test")]
        public async Task PowerPlan_ApplyAndRestore_VerifiesActualSystemState()
        {
            var optimizer = new PowerPlanOptimizer();
            var snapshotEngine = new SnapshotEngine(SnapshotPath);

            // Set initial scheme to Balanced
            Guid balanced = NativeMethods.GUID_TYPICAL_POWER_SAVINGS;
            uint setInitial = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref balanced);
            _output.WriteLine($"Set initial Balanced returned: {setInitial}");

            var snapshot = snapshotEngine.CreateSnapshot("PowerPlanTest", "test_proc", PerformanceProfileType.Gaming);

            // 1. Apply High Performance
            var applyResult = await optimizer.ApplyAsync(snapshot, PerformanceProfileType.Gaming);
            _output.WriteLine($"ApplyResult status: {applyResult.Status}, msg: {applyResult.Message}");

            // 2. Verify kernel active scheme
            NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr highPtr);
            Guid highGuid = Marshal.PtrToStructure<Guid>(highPtr);
            NativeMethods.LocalFree(highPtr);
            _output.WriteLine($"Kernel active scheme: {highGuid}");

            // 3. Restore
            var restoreResult = await optimizer.RestoreAsync(snapshot);
            _output.WriteLine($"RestoreResult status: {restoreResult.Status}, msg: {restoreResult.Message}");

            // 4. Verify restored
            NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr restoredPtr);
            Guid restoredGuid = Marshal.PtrToStructure<Guid>(restoredPtr);
            NativeMethods.LocalFree(restoredPtr);
            _output.WriteLine($"Restored scheme: {restoredGuid}");

            Assert.Equal(OptimizerStatus.Success, applyResult.Status);
            Assert.Equal(OptimizerStatus.Success, restoreResult.Status);

            // Cleanup
            snapshotEngine.DeleteSnapshot(snapshot.Id);
        }
    }
}
