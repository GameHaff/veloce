using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    public class FakeMutableResourceOptimizer : IOptimizer, IItemRestoreOptimizer
    {
        public string Id { get; set; } = "FakeMutable";
        public string Name => Id;
        public string Description => "Fake Mutable Resource";
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public bool IsSupported() => true;
        public string CurrentValue { get; set; } = "A";
        public bool SucceedOnPrepare { get; set; } = true;
        public bool SucceedOnApply { get; set; } = true;
        public bool MutateBeforeApplyFailure { get; set; }
        public bool ThrowAfterMutationWithoutFlag { get; set; }
        public bool SucceedOnRestore { get; set; } = true;
        public bool ForceVerifyFailure { get; set; }
        public int PrepareCalls { get; private set; }
        public int ApplyCalls { get; private set; }
        public List<string>? RestoreOrder { get; set; }
        public List<string>? RestoreItemOrder { get; set; }
        public Action<OptimizationPreparation>? OnApply { get; set; }

        public Task<string> QueryCurrentValueAsync() => Task.FromResult(CurrentValue);
        public Task<OptimizationPreparation> PrepareAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            PrepareCalls++;
            if (!SucceedOnPrepare) return Task.FromResult(OptimizationPreparation.Complete(Id, snapshot,
                new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "BeforeValue query failed" }));
            var item = new SnapshotItem { Category = Id, TargetName = "FakeResource", BeforeValue = CurrentValue, TargetValue = "B", IsRestorable = true };
            snapshot.Items.Add(item);
            return Task.FromResult(OptimizationPreparation.Ready(Id, snapshot, item));
        }
        public Task<OptimizationResult> ApplyAsync(OptimizationPreparation preparation)
        {
            var item = preparation.RequireDurableItem(Id);
            ApplyCalls++;
            OnApply?.Invoke(preparation);
            if (ThrowAfterMutationWithoutFlag)
            {
                CurrentValue = "Partial";
                throw new InvalidOperationException("Unexpected exception after mutation");
            }
            if (SucceedOnApply)
            {
                CurrentValue = "B"; item.IsMutated = true; item.Status = OptimizerStatus.Success; item.AfterActualValue = CurrentValue;
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Success, Message = "Applied B" });
            }
            if (MutateBeforeApplyFailure) { CurrentValue = "Partial"; item.IsMutated = true; item.AfterActualValue = CurrentValue; }
            item.Status = OptimizerStatus.Failed;
            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Failed Apply" });
        }
        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            RestoreOrder?.Add(Id);
            var item = snapshot.Items.LastOrDefault(i => i.Category == Id && (i.IsMutated || i.MutationMayHaveOccurred));
            return item == null
                ? Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Skipped, Message = "No item" })
                : RestoreItemCore(item);
        }

        public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
        {
            RestoreOrder?.Add(Id);
            RestoreItemOrder?.Add(Id + ":" + item.TargetName);
            return RestoreItemCore(item);
        }

        private Task<OptimizationResult> RestoreItemCore(SnapshotItem item)
        {
            if (SucceedOnRestore) CurrentValue = item.BeforeValue;
            if (ForceVerifyFailure || CurrentValue != item.BeforeValue)
                return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Failed, Message = "Restore validation failed" });
            return Task.FromResult(new OptimizationResult { OptimizerName = Name, Status = OptimizerStatus.Success, Message = "Restored" });
        }
    }

    public class FailingSnapshotEngine : SnapshotEngine
    {
        public FailingSnapshotEngine(string storagePath) : base(storagePath) { }
        public int SaveCalls { get; set; } = 0;
        public Func<int, bool> SaveBehavior { get; set; } = _ => true;

        public override bool SaveSnapshot(SnapshotRecord snapshot)
        {
            SaveCalls++;
            if (SaveBehavior(SaveCalls))
            {
                return base.SaveSnapshot(snapshot);
            }
            return false;
        }
    }

    public class BoostEngineFailureTests : IsolatedTest
    {
        [Fact]
        public async Task InitialPersistenceFailure_PreventsAllMutation()
        {
            var store = new FailingSnapshotEngine(SnapshotPath) { SaveBehavior = call => false };
            var resource = new FakeMutableResourceOptimizer();
            var summary = await new BoostEngine(store, new[] { resource }).BoostAsync("T", "t", PerformanceProfileType.Safe);
            Assert.Equal(0, resource.PrepareCalls);
            Assert.Equal(0, resource.ApplyCalls);
            Assert.Equal("A", resource.CurrentValue);
            Assert.True(summary.PersistenceFailed);
        }

        [Fact]
        public async Task BeforeValuePersistenceFailure_PreventsApply()
        {
            var store = new FailingSnapshotEngine(SnapshotPath) { SaveBehavior = call => call != 2 };
            var resource = new FakeMutableResourceOptimizer();
            var summary = await new BoostEngine(store, new[] { resource }).BoostAsync("T", "t", PerformanceProfileType.Safe);
            Assert.Equal(1, resource.PrepareCalls);
            Assert.Equal(0, resource.ApplyCalls);
            Assert.Equal("A", resource.CurrentValue);
            Assert.True(summary.PersistenceFailed);
        }

        [Fact]
        public async Task Apply_SeesBeforeValueAlreadyDurable()
        {
            var store = new FailingSnapshotEngine(SnapshotPath);
            var resource = new FakeMutableResourceOptimizer();
            resource.OnApply = preparation =>
            {
                var disk = store.GetSnapshot(preparation.Snapshot.Id);
                Assert.NotNull(disk);
                var item = Assert.Single(disk.Items);
                Assert.True(item.BeforeValueCaptured);
                Assert.True(item.MutationMayHaveOccurred);
                Assert.Equal("A", item.BeforeValue);
                Assert.False(item.IsMutated);
            };
            var summary = await new BoostEngine(store, new[] { resource }).BoostAsync("T", "t", PerformanceProfileType.Safe);
            Assert.Equal(1, resource.ApplyCalls);
            Assert.Equal(1, summary.AppliedCount);
        }

        [Fact]
        public async Task ThirdFailure_RollsBackOnlyMutatedOptimizersInReverseOrder()
        {
            var order = new List<string>();
            var a = New("A", order); var b = New("B", order); var c = New("C", order); c.SucceedOnApply = false;
            var summary = await new BoostEngine(new FailingSnapshotEngine(SnapshotPath), new IOptimizer[] { a, b, c }).BoostAsync("T", "t", PerformanceProfileType.Safe);
            Assert.Equal(new[] { "B", "A" }, order);
            Assert.Equal("A", a.CurrentValue); Assert.Equal("A", b.CurrentValue); Assert.Equal("A", c.CurrentValue);
            Assert.True(summary.Snapshot!.IsRestored); Assert.False(summary.Snapshot.RecoveryRequired);
        }

        [Fact]
        public async Task PostMutationPersistenceFailure_RollsBackAndReportsPersistenceFailure()
        {
            var store = new FailingSnapshotEngine(SnapshotPath) { SaveBehavior = call => call != 3 };
            var resource = New("A");

            var summary = await new BoostEngine(store, new[] { resource }).BoostAsync("T", "t", PerformanceProfileType.Safe);

            Assert.Equal(1, resource.ApplyCalls);
            Assert.Equal("A", resource.CurrentValue);
            Assert.True(summary.PersistenceFailed);
            Assert.True(summary.Snapshot!.IsRestored);
            Assert.False(summary.Snapshot.RecoveryRequired);
        }

        [Fact]
        public async Task FinalPersistenceFailure_RemainsIndependentFromRecoveryRequirement()
        {
            var store = new FailingSnapshotEngine(SnapshotPath) { SaveBehavior = call => call != 4 };
            var resource = New("A");
            var summary = await new BoostEngine(store, new[] { resource }).BoostAsync("T", "t", PerformanceProfileType.Safe);

            Assert.Equal("B", resource.CurrentValue);
            Assert.True(summary.PersistenceFailed);
            Assert.False(summary.IsSuccessful);
            Assert.True(summary.Snapshot!.IsActive);
            Assert.False(summary.Snapshot.IsRestored);
            Assert.False(summary.Snapshot.RecoveryRequired);
            Assert.True(summary.Snapshot.PersistenceFailed);
            Assert.Equal(RecoveryReason.PersistenceFailed, summary.Snapshot.RecoveryReasons);
        }

        [Fact]
        public async Task RollbackFailure_SetsRecoveryRequired()
        {
            var a = New("A"); a.SucceedOnRestore = false;
            var b = New("B"); b.SucceedOnApply = false;
            var summary = await new BoostEngine(new FailingSnapshotEngine(SnapshotPath), new IOptimizer[] { a, b }).BoostAsync("T", "t", PerformanceProfileType.Safe);
            Assert.Equal("B", a.CurrentValue);
            Assert.True(summary.Snapshot!.RecoveryRequired); Assert.True(summary.Snapshot.IsActive); Assert.False(summary.Snapshot.IsRestored);
        }

        [Fact]
        public async Task RollbackSuccessWithPersistenceFailure_KeepsFailureVisible()
        {
            var store = new FailingSnapshotEngine(SnapshotPath) { SaveBehavior = call => call != 6 };
            var a = New("A"); var b = New("B"); b.SucceedOnApply = false;
            var summary = await new BoostEngine(store, new IOptimizer[] { a, b }).BoostAsync("T", "t", PerformanceProfileType.Safe);
            Assert.Equal("A", a.CurrentValue);
            Assert.True(summary.PersistenceFailed); Assert.True(summary.Snapshot!.IsRestored); Assert.False(summary.Snapshot.RecoveryRequired);
            Assert.True(summary.Snapshot.PersistenceFailed);
            Assert.Equal(RecoveryReason.PersistenceFailed, summary.Snapshot.RecoveryReasons);
            Assert.False(summary.IsSuccessful);
        }

        [Fact]
        public async Task RollbackAndPersistenceFailure_PreserveInMemoryRecovery()
        {
            var store = new FailingSnapshotEngine(SnapshotPath) { SaveBehavior = call => call != 6 };
            var a = New("A"); a.SucceedOnRestore = false;
            var b = New("B"); b.SucceedOnApply = false;
            var summary = await new BoostEngine(store, new IOptimizer[] { a, b }).BoostAsync("T", "t", PerformanceProfileType.Safe);
            Assert.Equal("B", a.CurrentValue);
            Assert.True(summary.PersistenceFailed); Assert.True(summary.Snapshot!.RecoveryRequired); Assert.True(summary.Snapshot.IsActive); Assert.False(summary.Snapshot.IsRestored);
        }

        [Fact]
        public async Task BeforeValueQueryFailure_PreventsMutationAndRollsBackEarlierWork()
        {
            var a = New("A"); var b = New("B"); b.SucceedOnPrepare = false;
            var summary = await new BoostEngine(new FailingSnapshotEngine(SnapshotPath), new IOptimizer[] { a, b }).BoostAsync("T", "t", PerformanceProfileType.Safe);
            Assert.Equal(0, b.ApplyCalls); Assert.Equal("A", a.CurrentValue); Assert.True(summary.Snapshot!.IsRestored);
        }

        [Fact]
        public async Task PartialMutationFailure_RollsBackCurrentThenEarlierOptimizers()
        {
            var order = new List<string>(); var a = New("A", order); var b = New("B", order); var c = New("C", order);
            c.SucceedOnApply = false; c.MutateBeforeApplyFailure = true;
            var summary = await new BoostEngine(new FailingSnapshotEngine(SnapshotPath), new IOptimizer[] { a, b, c }).BoostAsync("T", "t", PerformanceProfileType.Safe);
            Assert.Equal(new[] { "C", "B", "A" }, order);
            Assert.Equal("A", c.CurrentValue); Assert.Equal("A", b.CurrentValue); Assert.Equal("A", a.CurrentValue);
            Assert.True(summary.Snapshot!.IsRestored);
        }

        [Fact]
        public async Task ApplyWithoutDurablePreparation_IsRejectedBeforeMutation()
        {
            var resource = New("A");
            var snapshot = new SnapshotRecord();
            var preparation = await resource.PrepareAsync(snapshot, PerformanceProfileType.Safe);

            await Assert.ThrowsAsync<InvalidOperationException>(() => resource.ApplyAsync(preparation));
            Assert.Equal(0, resource.ApplyCalls);
            Assert.Equal("A", resource.CurrentValue);
        }

        [Fact]
        public async Task RecoveryFromPreparedJournal_UsesRecordedMutationOrder()
        {
            var order = new List<string>();
            var a = New("A", order); var b = New("B", order);
            var store = new FailingSnapshotEngine(SnapshotPath);
            var snapshot = store.CreateSnapshot("T", "t", PerformanceProfileType.Safe);
            await a.PrepareAsync(snapshot, PerformanceProfileType.Safe);
            await b.PrepareAsync(snapshot, PerformanceProfileType.Safe);
            foreach (var item in snapshot.Items) item.ResourceIdentity = SnapshotEngine.BuildResourceIdentity(item);
            Assert.True(store.SaveSnapshot(snapshot));

            a.CurrentValue = "B"; b.CurrentValue = "B";
            var reloaded = Assert.IsType<SnapshotRecord>(store.GetSnapshot(snapshot.Id));
            Assert.All(reloaded.Items, item =>
            {
                Assert.True(item.MutationMayHaveOccurred);
                Assert.False(item.IsMutated);
            });

            Assert.True(await new BoostEngine(store, new IOptimizer[] { b, a }).RestoreSnapshotAsync(reloaded));
            Assert.Equal(new[] { "B", "A" }, order);
            Assert.Equal("A", a.CurrentValue); Assert.Equal("A", b.CurrentValue);
        }

        [Fact]
        public async Task ExceptionAfterUnrecordedMutation_RollsBackCurrentThenEarlierOptimizers()
        {
            var order = new List<string>();
            var a = New("A", order); var b = New("B", order); var c = New("C", order);
            c.ThrowAfterMutationWithoutFlag = true;

            var summary = await new BoostEngine(new FailingSnapshotEngine(SnapshotPath), new IOptimizer[] { a, b, c }).BoostAsync("T", "t", PerformanceProfileType.Safe);

            Assert.Equal(new[] { "C", "B", "A" }, order);
            Assert.Equal("A", a.CurrentValue); Assert.Equal("A", b.CurrentValue); Assert.Equal("A", c.CurrentValue);
            Assert.True(summary.Snapshot!.IsRestored);
        }

        private static FakeMutableResourceOptimizer New(string id, List<string>? order = null) => new() { Id = id, RestoreOrder = order };
    }
}
