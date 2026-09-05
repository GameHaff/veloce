using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Optimization;
using Veloce.Optimization.Optimizers;
using Xunit;

namespace Veloce.Tests;

public sealed class SnapshotArbitrationTests : IsolatedTest
{
    [Fact]
    public async Task NewestSnapshotMustRestoreBeforeEarlierSnapshotForSameResource()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var resource = new FakeMutableResourceOptimizer { Id = "Shared" };
        var first = Save(store, "first", "A", "B", "shared-resource", DateTime.UtcNow.AddMinutes(-1));
        var second = Save(store, "second", "B", "C", "shared-resource", DateTime.UtcNow);
        resource.CurrentValue = "C";
        var engine = new BoostEngine(store, new[] { resource });

        Assert.False(await engine.RestoreSnapshotAsync(first));
        Assert.Equal("C", resource.CurrentValue);
        Assert.True(first.RecoveryReasons.HasFlag(RecoveryReason.SupersededResource));

        Assert.True(await engine.RestoreSnapshotAsync(second));
        Assert.Equal("B", resource.CurrentValue);
        Assert.True(await engine.RestoreSnapshotAsync(first));
        Assert.Equal("A", resource.CurrentValue);
    }

    [Fact]
    public async Task DifferentResourcesRestoreIndependently()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var firstResource = new FakeMutableResourceOptimizer { Id = "First" };
        var secondResource = new FakeMutableResourceOptimizer { Id = "Second" };
        var first = Save(store, "first", "A", "B", "resource-one", DateTime.UtcNow.AddMinutes(-1), "First");
        var second = Save(store, "second", "A", "C", "resource-two", DateTime.UtcNow, "Second");
        firstResource.CurrentValue = "B";
        secondResource.CurrentValue = "C";
        var engine = new BoostEngine(store, new[] { firstResource, secondResource });

        Assert.True(await engine.RestoreSnapshotAsync(first));
        Assert.Equal("A", firstResource.CurrentValue);
        Assert.Equal("C", secondResource.CurrentValue);
    }

    [Fact]
    public async Task SameOptimizerItemsRestoreInReverseItemOrder()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var snapshot = new SnapshotRecord { Id = "repeated", CreatedAt = DateTime.UtcNow, IsActive = true };
        snapshot.Items.Add(new SnapshotItem { Category = "Repeated", TargetName = "first", ResourceIdentity = "first", BeforeValue = "A", BeforeValueCaptured = true, MutationMayHaveOccurred = true, IsMutated = true, IsRestorable = true });
        snapshot.Items.Add(new SnapshotItem { Category = "Repeated", TargetName = "second", ResourceIdentity = "second", BeforeValue = "B", BeforeValueCaptured = true, MutationMayHaveOccurred = true, IsMutated = true, IsRestorable = true });
        Assert.True(store.SaveSnapshot(snapshot));
        var order = new System.Collections.Generic.List<string>();
        var optimizer = new FakeMutableResourceOptimizer { Id = "Repeated", CurrentValue = "C", RestoreItemOrder = order };

        Assert.True(await new BoostEngine(store, new[] { optimizer }).RestoreSnapshotAsync(snapshot));
        Assert.Equal(new[] { "Repeated:second", "Repeated:first" }, order);
        Assert.Equal("A", optimizer.CurrentValue);
    }

    [Fact]
    public async Task DuplicateItemsWithoutItemRestoreContractAreBlockedBeforeMutation()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var snapshot = new SnapshotRecord { Id = "unsupported-repeated", CreatedAt = DateTime.UtcNow, IsActive = true };
        snapshot.Items.Add(new SnapshotItem { Category = "Memory", TargetName = "one", ResourceIdentity = "one", BeforeValue = "A", BeforeValueCaptured = true, MutationMayHaveOccurred = true, IsMutated = true, IsRestorable = true });
        snapshot.Items.Add(new SnapshotItem { Category = "Memory", TargetName = "two", ResourceIdentity = "two", BeforeValue = "B", BeforeValueCaptured = true, MutationMayHaveOccurred = true, IsMutated = true, IsRestorable = true });
        Assert.True(store.SaveSnapshot(snapshot));

        Assert.False(await new BoostEngine(store, new IOptimizer[] { new MemoryOptimizer() }).RestoreSnapshotAsync(snapshot));
        Assert.True(snapshot.RecoveryRequired);
        Assert.True(snapshot.RecoveryReasons.HasFlag(RecoveryReason.IncompleteMutationJournal));
    }

    [Fact]
    public void ReloadKeepsResourceIdentityForConflictArbitration()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var snapshot = Save(store, "persisted", "A", "B", "resource-one", DateTime.UtcNow);
        var reloaded = Assert.IsType<SnapshotRecord>(new SnapshotEngine(SnapshotPath).GetSnapshot(snapshot.Id));

        Assert.Equal("resource-one", reloaded.Items[0].ResourceIdentity);
    }

    [Fact]
    public async Task LegacyIdentityIsNotSynthesizedWhilePersistingBlockedRecovery()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var legacy = new SnapshotRecord { Id = "legacy-no-identity", CreatedAt = DateTime.UtcNow, IsActive = true };
        legacy.Items.Add(new SnapshotItem { Category = "Shared", TargetName = "unknown", BeforeValue = "A", BeforeValueCaptured = true, IsRestorable = true, IsMutated = true });
        Assert.True(store.SaveSnapshot(legacy));
        var resource = new FakeMutableResourceOptimizer { Id = "Shared", CurrentValue = "B" };

        Assert.False(await new BoostEngine(store, new[] { resource }).RestoreSnapshotAsync(legacy));
        Assert.Null(Assert.IsType<SnapshotRecord>(store.GetSnapshot(legacy.Id)).Items[0].ResourceIdentity);
        Assert.False(await new BoostEngine(store, new[] { resource }).RestoreSnapshotAsync(legacy));
        Assert.Equal("B", resource.CurrentValue);
    }

    [Fact]
    public async Task LegacyItemWithoutResourceIdentityIsNotRestoredByGuessing()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var legacy = new SnapshotRecord { Id = Guid.NewGuid().ToString("N"), CreatedAt = DateTime.UtcNow, IsActive = true };
        legacy.Items.Add(new SnapshotItem { Category = "Shared", TargetName = "unknown", BeforeValue = "A", BeforeValueCaptured = true, IsRestorable = true, IsMutated = true });
        File.WriteAllText(Path.Combine(SnapshotPath, legacy.Id + ".json"), JsonSerializer.Serialize(legacy));
        var resource = new FakeMutableResourceOptimizer { Id = "Shared", CurrentValue = "B" };

        Assert.False(await new BoostEngine(store, new[] { resource }).RestoreSnapshotAsync(legacy));
        Assert.Equal("B", resource.CurrentValue);
        Assert.True(legacy.RecoveryReasons.HasFlag(RecoveryReason.LegacyUnknown));
    }

    private static SnapshotRecord Save(SnapshotEngine store, string id, string before, string after, string resourceIdentity, DateTime created, string category = "Shared")
    {
        var snapshot = new SnapshotRecord { Id = id, CreatedAt = created, IsActive = true, IsRestored = false };
        snapshot.Items.Add(new SnapshotItem { Category = category, TargetName = resourceIdentity, ResourceIdentity = resourceIdentity, BeforeValue = before, TargetValue = after, AfterActualValue = after, BeforeValueCaptured = true, MutationMayHaveOccurred = true, IsMutated = true, IsRestorable = true });
        Assert.True(store.SaveSnapshot(snapshot));
        return snapshot;
    }
}
