using System;
using Veloce.Core.Models;
using Veloce.Core.State;
using Xunit;

namespace Veloce.Tests
{
    public class StateMachineTests : IsolatedTest
    {
        [Fact]
        public void InitialState_ShouldBeIdle()
        {
            var sm = new VeloceStateMachine();
            Assert.Equal(OptimizationState.Idle, sm.CurrentState);
            Assert.Equal("SYSTEM READY", sm.StatusDescription);
            Assert.Empty(sm.ActiveGameName);
        }

        [Fact]
        public void FullGameLifecycle_TransitionsSuccessfully()
        {
            var sm = new VeloceStateMachine();
            string game = "VALORANT";

            // 1. Game Detected
            bool t1 = sm.TransitionTo(OptimizationState.Detecting, game);
            Assert.True(t1);
            Assert.Equal(OptimizationState.Detecting, sm.CurrentState);
            Assert.Equal(game, sm.ActiveGameName);

            // 2. Snapshotting
            bool t2 = sm.TransitionTo(OptimizationState.Snapshotting, game);
            Assert.True(t2);
            Assert.Equal(OptimizationState.Snapshotting, sm.CurrentState);

            // 3. Boosting
            bool t3 = sm.TransitionTo(OptimizationState.Boosting, game);
            Assert.True(t3);
            Assert.Equal(OptimizationState.Boosting, sm.CurrentState);

            // 4. Boost Active
            bool t4 = sm.TransitionTo(OptimizationState.BoostActive, game);
            Assert.True(t4);
            Assert.Equal(OptimizationState.BoostActive, sm.CurrentState);

            // 5. Restoring
            bool t5 = sm.TransitionTo(OptimizationState.Restoring, game);
            Assert.True(t5);
            Assert.Equal(OptimizationState.Restoring, sm.CurrentState);

            // 6. Restored
            bool t6 = sm.TransitionTo(OptimizationState.Restored, game);
            Assert.True(t6);
            Assert.Equal(OptimizationState.Restored, sm.CurrentState);

            // 7. Back to Idle
            bool t7 = sm.TransitionTo(OptimizationState.Idle);
            Assert.True(t7);
            Assert.Equal(OptimizationState.Idle, sm.CurrentState);
            Assert.Empty(sm.ActiveGameName);
        }
    }
}
