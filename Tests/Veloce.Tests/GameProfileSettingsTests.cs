using System;
using System.IO;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.GameDetection;
using Veloce.Optimization.Optimizers;
using Xunit;

namespace Veloce.Tests;

public sealed class GameProfileSettingsTests
{
    [Fact]
    public void ReviewedOptionsPersistWithGameMetadataAndRejectStaleReviews()
    {
        string directory = Path.Combine(Path.GetTempPath(), "veloce-profile-" + Guid.NewGuid().ToString("N"));
        try
        {
            var repo = new GameProfileRepository(directory);
            var profile = new GameProfile
            {
                Name = "Profile settings fixture", ProcessName = "veloce-settings-fixture", Launcher = "Example",
                LaunchArguments = "--fixture", ProfileType = PerformanceProfileType.Balanced, IsCustom = true
            };
            repo.AddOrUpdateProfile(profile);
            var original = GameProfileSettings.From(profile);
            var updated = new GameProfileSettings(false, false, ProcessPriorityLevel.Unchanged, GameProfile.KeepCurrentPowerPlan);
            var played = new DateTime(2026, 1, 1, 16, 0, 0, DateTimeKind.Local);
            repo.RecordPlayed(profile.Id, played);

            Assert.Equal(GameProfileUpdateResult.Updated, repo.TryUpdateSettings(profile.Id, original, updated));
            Assert.Equal(GameProfileUpdateResult.ChangedSinceReview, repo.TryUpdateSettings(profile.Id, original, original));
            var restored = Assert.Single(new GameProfileRepository(directory).GetAllProfiles(), entry => entry.Id == profile.Id);
            Assert.Equal(updated, GameProfileSettings.From(restored));
            Assert.Equal(played, restored.LastPlayed);
            Assert.Equal(profile.Launcher, restored.Launcher);
            Assert.Equal(profile.LaunchArguments, restored.LaunchArguments);
            Assert.Equal(profile.ProfileType, restored.ProfileType);
            Assert.True(restored.IsCustom);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void UnwritableProfileStorageLeavesOriginalOptionsInMemory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "veloce-profile-" + Guid.NewGuid().ToString("N"));
        try
        {
            var repo = new GameProfileRepository(directory);
            var profile = Assert.Single(repo.GetAllProfiles(), entry => entry.ProcessName == "MapleStory");
            var original = GameProfileSettings.From(profile);
            string storage = Path.Combine(directory, "games.json");
            File.Move(storage, storage + ".saved");
            Directory.CreateDirectory(storage);

            Assert.Equal(GameProfileUpdateResult.StorageFailed,
                repo.TryUpdateSettings(profile.Id, original, original with { AutoBoost = !original.AutoBoost }));
            Assert.Equal(original, GameProfileSettings.From(profile));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task KeepCurrentSkipsBothOptimizationMutations()
    {
        var snapshot = new SnapshotRecord
        {
            RequestedProfile = new GameProfile
            {
                PowerPlanGuid = GameProfile.KeepCurrentPowerPlan,
                Priority = ProcessPriorityLevel.Unchanged
            }
        };

        Assert.Equal(OptimizerStatus.Skipped, (await new PowerPlanOptimizer().ApplyAsync(snapshot, PerformanceProfileType.Gaming)).Status);
        Assert.Equal(OptimizerStatus.Skipped, (await new ProcessPriorityOptimizer().ApplyAsync(snapshot, PerformanceProfileType.Gaming)).Status);
        Assert.Empty(snapshot.Items);
    }
}
