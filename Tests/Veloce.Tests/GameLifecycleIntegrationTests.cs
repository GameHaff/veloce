using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Core.State;
using Veloce.GameDetection;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    public class GameLifecycleIntegrationTests
    {
        [Fact(Skip = "Opt-in Real System Mutation Test")]
        public async Task GameDetectionAndBoostLifecycle_ExecutesDeterministicStateTransitions()
        {
            var stateMachine = new VeloceStateMachine();
            var snapshotEngine = new SnapshotEngine();
            var boostEngine = new BoostEngine(snapshotEngine);
            var repo = new GameProfileRepository();

            string testGameName = "LifecycleIntegrationTestGame";
            var currentProc = Process.GetCurrentProcess();

            var testProfile = new GameProfile
            {
                Name = testGameName,
                ProcessName = currentProc.ProcessName,
                AutoBoost = true,
                AutoRestore = true,
                Priority = ProcessPriorityLevel.AboveNormal,
                ProfileType = PerformanceProfileType.Balanced
            };
            repo.AddOrUpdateProfile(testProfile);
            SnapshotRecord? snapshot = null;
            bool restored = false;
            try
            {
                // Transition 1: Idle -> Detecting
                stateMachine.TransitionTo(OptimizationState.Detecting, testGameName);
                Assert.Equal(OptimizationState.Detecting, stateMachine.CurrentState);

                // Transition 2: Detecting -> Snapshotting
                stateMachine.TransitionTo(OptimizationState.Snapshotting, testGameName);
                Assert.Equal(OptimizationState.Snapshotting, stateMachine.CurrentState);

                // Transition 3: Snapshotting -> Boosting
                stateMachine.TransitionTo(OptimizationState.Boosting, testGameName);
                var boostSummary = await boostEngine.BoostAsync(testGameName, currentProc.ProcessName, testProfile.ProfileType, currentProc);
                Assert.NotNull(boostSummary.Snapshot);
                snapshot = boostSummary.Snapshot;

                // Transition 4: Boosting -> Boost Active
                stateMachine.TransitionTo(OptimizationState.BoostActive, testGameName);
                Assert.Equal(OptimizationState.BoostActive, stateMachine.CurrentState);
                Assert.Equal(testGameName, stateMachine.ActiveGameName);

                // Transition 5: Boost Active -> Restoring (Simulate game exit)
                stateMachine.TransitionTo(OptimizationState.Restoring, testGameName);
                Assert.Equal(OptimizationState.Restoring, stateMachine.CurrentState);

                restored = await boostEngine.RestoreSnapshotAsync(boostSummary.Snapshot);
                Assert.True(restored);

                // Transition 6: Restoring -> Restored -> Idle
                stateMachine.TransitionTo(OptimizationState.Restored, testGameName);
                Assert.Equal(OptimizationState.Restored, stateMachine.CurrentState);

                stateMachine.TransitionTo(OptimizationState.Idle);
                Assert.Equal(OptimizationState.Idle, stateMachine.CurrentState);
                Assert.Empty(stateMachine.ActiveGameName);
            }
            finally
            {
                // Always clean up, even when an assertion fails: a leftover profile for the test host
                // process would make the app auto-boost later test runs.
                if (snapshot != null)
                {
                    if (!restored)
                    {
                        try { await boostEngine.RestoreSnapshotAsync(snapshot); } catch { }
                    }
                    snapshotEngine.DeleteSnapshot(snapshot.Id);
                }
                repo.DeleteProfile(testProfile.Id);
            }
        }
    }
}
