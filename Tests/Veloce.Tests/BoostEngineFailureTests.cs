using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    public class MockFailingOptimizer : IOptimizer
    {
        public string Id => "MockFail";
        public string Name => "Mock Failing Optimizer";
        public string Description => "Always fails";
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;

        public bool IsSupported() => true;
        public Task<string> QueryCurrentValueAsync() => Task.FromResult("Mock");

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                Status = OptimizerStatus.Failed,
                Message = "Injected failure"
            });
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                Status = OptimizerStatus.Failed,
                Message = "Injected restore failure"
            });
        }
    }

    public class MockSuccessOptimizer : IOptimizer
    {
        public string Id => "MockSuccess";
        public string Name => "Mock Success Optimizer";
        public string Description => "Always succeeds";
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;

        public bool IsSupported() => true;
        public Task<string> QueryCurrentValueAsync() => Task.FromResult("Mock");

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            snapshot.Items.Add(new SnapshotItem { Category = "Mock", IsRestorable = true, IsMutated = true, TargetName = "Mock", Status = OptimizerStatus.Success });
            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                Status = OptimizerStatus.Success,
                Message = "Injected success"
            });
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            return Task.FromResult(new OptimizationResult
            {
                OptimizerName = Name,
                Status = OptimizerStatus.Success,
                Message = "Injected restore success"
            });
        }
    }

    public class BoostEngineFailureTests
    {
        [Fact]
        public async Task BoostEngine_WithFailingOptimizer_StopsAndRollsBack()
        {
            var snapshotEngine = new SnapshotEngine();
            var optimizers = new List<IOptimizer> { new MockSuccessOptimizer(), new MockFailingOptimizer(), new MockSuccessOptimizer() };
            var engine = new BoostEngine(snapshotEngine, optimizers);
            
            var result = await engine.BoostAsync("TestGame", "test.exe", PerformanceProfileType.Gaming);
            
            Assert.False(result.IsFullySuccessful);
            Assert.Contains(result.Results, r => r.Status == OptimizerStatus.Failed);
            
            // The 3rd optimizer should not run because it aborted
            Assert.DoesNotContain(result.Results, r => r.OptimizerName == "Mock Success Optimizer" && result.Results.IndexOf(r) == 2);
        }

        [Fact]
        public async Task BoostEngine_RestoreWithFailingOptimizer_SetsRecoveryRequired()
        {
            var snapshotEngine = new SnapshotEngine();
            var optimizers = new List<IOptimizer> { new MockSuccessOptimizer(), new MockFailingOptimizer() };
            var engine = new BoostEngine(snapshotEngine, optimizers);
            
            var snapshot = snapshotEngine.CreateSnapshot("TestGame", "test.exe", PerformanceProfileType.Gaming);
            snapshot.Items.Add(new SnapshotItem { Category = "Mock", IsRestorable = true, IsMutated = true, TargetName = "Mock" });
            
            var result = await engine.RestoreSnapshotAsync(snapshot);
            
            Assert.False(result.IsFullySuccessful);
            Assert.True(snapshot.RecoveryRequired);
            Assert.False(snapshot.IsRestored);
        }
    }
}
