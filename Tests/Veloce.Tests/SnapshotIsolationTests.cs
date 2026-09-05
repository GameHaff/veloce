using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.Recovery;
using Veloce.Core.Snapshot;
using Veloce.GameDetection;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests;

public class SnapshotIsolationTests : IsolatedTest
{
    [Fact]
    public async Task SaveReloadAndRestore_UsesOnlyInjectedStorage()
    {
        var store = new SnapshotEngine(SnapshotPath);
        var resource = new FakeMutableResourceOptimizer();
        var boost = new BoostEngine(store, new IOptimizer[] { resource });
        var summary = await boost.BoostAsync("Isolated", "fixture.exe", PerformanceProfileType.Safe);
        Assert.NotNull(summary.Snapshot);
        Assert.Equal(Path.GetFullPath(SnapshotPath), store.StorageDirectory);
        Assert.True(File.Exists(Path.Combine(SnapshotPath, summary.Snapshot.Id + ".json")));
        var reopened = new SnapshotEngine(SnapshotPath);
        var recovery = new CrashRecoveryEngine(reopened, _ => SessionOwnerState.Ended); // Simulate the owner ending before reopen.
        Assert.True(recovery.HasUnfinishedSessions(out var sessions));
        var saved = Assert.Single(sessions);
        Assert.Equal(summary.Snapshot.Id, saved.Id);
        Assert.True(await new BoostEngine(reopened, new IOptimizer[] { resource }).RestoreSnapshotAsync(saved));
        Assert.Equal("A", resource.CurrentValue);
        Assert.False(recovery.HasUnfinishedSessions(out _));
        var restored = reopened.GetSnapshot(saved.Id);
        Assert.NotNull(restored);
        Assert.True(restored.IsRestored);
        Assert.False(restored.IsActive);
        Assert.False(restored.RecoveryRequired);
    }

    [Fact]
    public async Task SeparateStores_WithSameSnapshotId_DoNotCollide()
    {
        using var otherDirectory = new TestDirectory();
        var first = new SnapshotEngine(SnapshotPath);
        var second = new SnapshotEngine(otherDirectory.Path);
        var a = first.CreateSnapshot("First", "a.exe", PerformanceProfileType.Safe);
        var b = second.CreateSnapshot("Second", "b.exe", PerformanceProfileType.Safe);
        b.Id = a.Id;
        var results = await Task.WhenAll(Task.Run(() => first.SaveSnapshot(a)), Task.Run(() => second.SaveSnapshot(b)));
        Assert.All(results, success => Assert.True(success));
        Assert.Equal("First", first.GetSnapshot(a.Id)!.GameName);
        Assert.Equal("Second", second.GetSnapshot(b.Id)!.GameName);
        first.DeleteSnapshot(a.Id);
        Assert.Empty(first.GetAllSnapshots());
        Assert.Single(second.GetAllSnapshots());
    }

    [Fact]
    public void FailureInjection_BaseSaveRemainsInInjectedStore()
    {
        var store = new FailingSnapshotEngine(SnapshotPath) { SaveBehavior = call => call == 1 };
        var snapshot = store.CreateSnapshot("Before", "fake.exe", PerformanceProfileType.Safe);
        Assert.True(store.SaveSnapshot(snapshot));
        snapshot.GameName = "NotPersisted";
        Assert.False(store.SaveSnapshot(snapshot));
        Assert.Equal(2, store.SaveCalls);
        Assert.Equal(Path.GetFullPath(SnapshotPath), store.StorageDirectory);
        Assert.Equal("Before", new SnapshotEngine(SnapshotPath).GetSnapshot(snapshot.Id)!.GameName);
    }

    [Fact]
    public void UnwritableInjectedStore_DoesNotFallBackToProduction()
    {
        string blocked = Path.Combine(StorageRoot, "blocked");
        File.WriteAllText(blocked, "A file cannot be a snapshot directory");
        var store = new SnapshotEngine(blocked);
        var snapshot = store.CreateSnapshot("Fail", "fake.exe", PerformanceProfileType.Safe);
        Assert.False(store.SaveSnapshot(snapshot));
        Assert.False(snapshot.IsPersisted);
        Assert.Equal(blocked, store.StorageDirectory);
        Assert.Null(store.GetSnapshot(snapshot.Id));
        Assert.NotEmpty(CapturedLogs.Where(entry => entry.Level == LogLevel.Error));
    }

    [Fact]
    public void OwnedDirectory_IsCleanedWhenBodyThrows()
    {
        string? ownedPath = null;
        var error = Assert.Throws<InvalidOperationException>((Action)(() =>
        {
            using var directory = new TestDirectory();
            ownedPath = directory.Path;
            File.WriteAllText(Path.Combine(directory.Path, "fixture.json"), "fixture");
            throw new InvalidOperationException("Original test failure");
        }));
        Assert.Equal("Original test failure", error.Message);
        Assert.NotNull(ownedPath);
        Assert.False(Directory.Exists(ownedPath));
    }

    [Fact]
    public void AncillaryStorageAndLocalization_UseInjectedDependencies()
    {
        ConfigurationManager.Save(new AppConfig { Language = "en-US" });
        Assert.Equal("en-US", ConfigurationManager.Load().Language);
        Assert.True(File.Exists(Path.Combine(StorageRoot, "config.json")));
        var repo = new GameProfileRepository(Path.Combine(StorageRoot, "Profiles"));
        Assert.NotEmpty(repo.GetAllProfiles());
        Assert.True(File.Exists(Path.Combine(StorageRoot, "Profiles", "games.json")));
        _ = LocalizationManager.Instance["Isolation_Missing_Key"];
        Assert.Contains(CapturedLogs, entry => entry.Source == "Localization" && entry.Message.Contains("Isolation_Missing_Key"));
    }

    [Fact]
    public void AllTestClasses_InstallIsolatedConfigAndLogging()
    {
        var classes = typeof(SnapshotIsolationTests).Assembly.GetTypes().Where(type => type.GetMethods()
            .Any(method => method.GetCustomAttribute<FactAttribute>() != null));
        Assert.NotEmpty(classes);
        Assert.All(classes, type => Assert.True(typeof(IsolatedTest).IsAssignableFrom(type), type.FullName));
    }

    [Fact]
    public void TestSources_RequireExplicitStorageAndUiDependencies()
    {
        string directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
        var files = Directory.GetFiles(directory, "*.cs");
        Assert.NotEmpty(files);
        var forbidden = new Regex(@"new\s+(SnapshotEngine|GameProfileRepository|MainViewModel|MainWindow)\s*\(\s*\)");
        foreach (string file in files)
            Assert.False(forbidden.IsMatch(File.ReadAllText(file)), $"Implicit production dependency in {file}");
    }
}
