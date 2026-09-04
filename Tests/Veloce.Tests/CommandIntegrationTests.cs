using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Cleaner;
using Veloce.Core.Configuration;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.GameDetection;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    public class CommandIntegrationTests : IsolatedTest
    {
        [Trait("Category", "WindowsIntegration")]
        [WindowsIntegrationFact("Opt-in Real System Mutation Test")]
        public async Task BoostCommand_ExecutesBackendOptimization_CreatesSnapshotAndVerifiesActiveState()
        {
            var snapshotEngine = new SnapshotEngine(SnapshotPath);
            var boostEngine = new BoostEngine(snapshotEngine);

            var summary = await boostEngine.BoostAsync("TestCommandGame", "test_cmd.exe", PerformanceProfileType.Gaming);
            Assert.NotNull(summary.Snapshot);
            Assert.True(summary.AppliedCount >= 1);
            Assert.True(summary.Snapshot.IsActive);

            bool restored = await boostEngine.RestoreSnapshotAsync(summary.Snapshot);
            Assert.True(restored);
            Assert.False(summary.Snapshot.IsActive);

            snapshotEngine.DeleteSnapshot(summary.Snapshot.Id);
        }

        [Trait("Category", "WindowsIntegration")]
        [WindowsIntegrationFact("Opt-in Real System Mutation Test")]
        public async Task CleanerCommand_ScansAndComputesCleanableStorage()
        {
            var cleanerEngine = new CleanerEngine();
            var scanResults = await cleanerEngine.ScanAllAsync();

            Assert.NotNull(scanResults);
            Assert.Equal(4, scanResults.Count); // Temp, WindowsTemp, ShaderCache, RecycleBin

            long totalBytes = scanResults.Sum(r => r.BytesTotal);
            Assert.True(totalBytes >= 0);
        }

        [Trait("Category", "WindowsIntegration")]
        [WindowsIntegrationFact("Opt-in Real System Mutation Test")]
        public void GameProfileCommand_AddsDeletesAndPersistsProfiles()
        {
            var repo = new GameProfileRepository(StorageRoot);
            string testId = Guid.NewGuid().ToString("N");
            var profile = new GameProfile
            {
                Id = testId,
                Name = "IntegrationTestProfile",
                ProcessName = "integration_test",
                AutoBoost = true,
                AutoRestore = true,
                Priority = ProcessPriorityLevel.High,
                ProfileType = PerformanceProfileType.Gaming
            };

            repo.AddOrUpdateProfile(profile);
            var retrieved = repo.FindByProcessName("integration_test");
            Assert.NotNull(retrieved);
            Assert.Equal("IntegrationTestProfile", retrieved.Name);
            Assert.True(retrieved.AutoBoost);

            // Toggle AutoBoost
            retrieved.AutoBoost = false;
            repo.AddOrUpdateProfile(retrieved);
            var updated = repo.FindByProcessName("integration_test");
            Assert.NotNull(updated);
            Assert.False(updated.AutoBoost);

            // Delete
            repo.DeleteProfile(testId);
            var deleted = repo.FindByProcessName("integration_test");
            Assert.Null(deleted);
        }

        [Trait("Category", "WindowsIntegration")]
        [WindowsIntegrationFact("Opt-in Real System Mutation Test")]
        public void SettingsCommand_SavesAndLoadsConfigurationAccurately()
        {
            var config = ConfigurationManager.Current;
            string originalLang = config.Language;

            config.Language = "en-US";
            config.EnableAutoBoost = true;
            config.EnableAutoRestore = true;
            ConfigurationManager.Save(config);

            var reloaded = ConfigurationManager.Load();
            Assert.Equal("en-US", reloaded.Language);
            Assert.True(reloaded.EnableAutoBoost);
            Assert.True(reloaded.EnableAutoRestore);

            // Restore baseline
            config.Language = originalLang;
            ConfigurationManager.Save(config);
        }
    }
}
