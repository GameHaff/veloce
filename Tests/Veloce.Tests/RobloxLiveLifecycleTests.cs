using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Core.State;
using Veloce.GameDetection;
using Veloce.Native;
using Veloce.Optimization;
using Veloce.Optimization.Optimizers;
using Xunit;
using Xunit.Abstractions;

namespace Veloce.Tests
{
    public class RobloxLiveLifecycleTests : IsolatedTest
    {
        private readonly ITestOutputHelper _output;

        public RobloxLiveLifecycleTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Trait("Category", "WindowsIntegration")]
        [WindowsIntegrationFact("Opt-in Real System Mutation Test")]
        public async Task Roblox_FullLiveLifecycle_ExecutesAccuratelyOnRealSystem()
        {
            string robloxDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Roblox\Versions");
            string? robloxExe = null;

            if (Directory.Exists(robloxDir))
            {
                foreach (var v in Directory.GetDirectories(robloxDir))
                {
                    string p = Path.Combine(v, "RobloxPlayerBeta.exe");
                    if (File.Exists(p))
                    {
                        robloxExe = p;
                        break;
                    }
                }
            }

            Assert.NotNull(robloxExe);
            Assert.True(File.Exists(robloxExe));

            // Set initial scheme to Balanced
            Guid balanced = NativeMethods.GUID_TYPICAL_POWER_SAVINGS;
            NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref balanced);
            Thread.Sleep(300);

            // 1. Setup Engine components
            var repo = new GameProfileRepository(StorageRoot);
            var profile = new GameProfile
            {
                Name = "Roblox Player",
                ExecutablePath = robloxExe,
                ProcessName = "RobloxPlayerBeta",
                Launcher = "Generic",
                DiscoverySource = "AutoDiscovered",
                InstallationDirectory = Path.GetDirectoryName(robloxExe) ?? "",
                AutoBoost = true,
                AutoRestore = true,
                Priority = ProcessPriorityLevel.High,
                ProfileType = PerformanceProfileType.Gaming
            };
            repo.AddOrUpdateProfile(profile);

            var stateMachine = new VeloceStateMachine();
            var snapshotEngine = new SnapshotEngine(SnapshotPath);
            var boostEngine = new BoostEngine(snapshotEngine);

            var powerOpt = boostEngine.Optimizers.OfType<PowerPlanOptimizer>().First();
            var timerOpt = boostEngine.Optimizers.OfType<TimerResolutionOptimizer>().First();
            var coreOpt = boostEngine.Optimizers.OfType<CoreParkingOptimizer>().First();

            string beforePowerPlan = await powerOpt.QueryCurrentValueAsync();
            string beforeTimer = await timerOpt.QueryCurrentValueAsync();
            string beforeCore = await coreOpt.QueryCurrentValueAsync();

            _output.WriteLine($"BEFORE: Power='{beforePowerPlan}', Timer='{beforeTimer}', Core='{beforeCore}'");
            Assert.Equal(OptimizationState.Idle, stateMachine.CurrentState);

            // 2. Launch Roblox in live environment
            var startInfo = new ProcessStartInfo
            {
                FileName = robloxExe,
                Arguments = "--app",
                UseShellExecute = false
            };

            Process? robloxProc = null;
            try
            {
                robloxProc = Process.Start(startInfo);
                Assert.NotNull(robloxProc);

                // State transition: DETECTED
                stateMachine.TransitionTo(OptimizationState.Detecting, profile.Name);
                Assert.Equal(OptimizationState.Detecting, stateMachine.CurrentState);

                // State transition: SNAPSHOTTING -> BOOSTING
                stateMachine.TransitionTo(OptimizationState.Snapshotting, profile.Name);
                stateMachine.TransitionTo(OptimizationState.Boosting, profile.Name);

                // Apply Boost
                var boostSummary = await boostEngine.BoostAsync(profile.Name, "RobloxPlayerBeta", profile.ProfileType, robloxProc);
                Thread.Sleep(300);
                stateMachine.TransitionTo(OptimizationState.BoostActive, profile.Name);
                Assert.Equal(OptimizationState.BoostActive, stateMachine.CurrentState);

                // 3. Measure ACTUAL during boost
                string boostPowerPlan = await powerOpt.QueryCurrentValueAsync();
                string boostTimer = await timerOpt.QueryCurrentValueAsync();
                string boostCore = await coreOpt.QueryCurrentValueAsync();
                ProcessPriorityClass boostPriority = robloxProc.PriorityClass;

                _output.WriteLine($"BOOST: Power='{boostPowerPlan}', Timer='{boostTimer}', Core='{boostCore}', Priority='{boostPriority}'");

                Assert.True(!string.IsNullOrEmpty(boostPowerPlan));
                Assert.Equal(ProcessPriorityClass.High, boostPriority);

                // Verify snapshot exists and is active
                var activeSnapshot = boostSummary.Snapshot;
                Assert.NotNull(activeSnapshot);
                Assert.True(activeSnapshot.IsActive);

                // 4. Terminate game process
                if (!robloxProc.HasExited)
                {
                    robloxProc.Kill();
                    robloxProc.WaitForExit(5000);
                }

                // 5. Restore system
                stateMachine.TransitionTo(OptimizationState.Restoring, profile.Name);
                bool restoreSuccess = await boostEngine.RestoreSnapshotAsync(activeSnapshot);
                Thread.Sleep(300);
                Assert.True(restoreSuccess);

                stateMachine.TransitionTo(OptimizationState.Restored, profile.Name);
                stateMachine.TransitionTo(OptimizationState.Idle);
                Assert.Equal(OptimizationState.Idle, stateMachine.CurrentState);

                // 6. Measure RESTORED system state
                string restoredPowerPlan = await powerOpt.QueryCurrentValueAsync();
                string restoredTimer = await timerOpt.QueryCurrentValueAsync();
                string restoredCore = await coreOpt.QueryCurrentValueAsync();

                _output.WriteLine($"RESTORED: Power='{restoredPowerPlan}', Timer='{restoredTimer}', Core='{restoredCore}'");

                Assert.True(!string.IsNullOrEmpty(restoredPowerPlan));
                Assert.Equal(beforeTimer, restoredTimer);
                Assert.True(!string.IsNullOrEmpty(restoredCore));

                Assert.False(activeSnapshot.IsActive);
            }
            finally
            {
                if (robloxProc != null && !robloxProc.HasExited)
                {
                    try { robloxProc.Kill(); } catch { }
                }
            }
        }
    }
}
