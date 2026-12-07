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
    public class CommandIntegrationTests
    {
        [Fact(Skip = "Opt-in Real System Mutation Test")]
        public async Task BoostCommand_ExecutesBackendOptimization_CreatesSnapshotAndVerifiesActiveState()
        {
            var snapshotEngine = new SnapshotEngine();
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

        [Fact]
        public async Task CleanerCommand_ScansAndComputesCleanableStorage()
        {
            var cleanerEngine = new CleanerEngine();
            var scanResults = await cleanerEngine.ScanAllAsync();

            Assert.NotNull(scanResults);
            Assert.Equal(6, scanResults.Count); // Temp, WindowsTemp, ShaderCache, RecycleBin, DeliveryOptimizationCache, CrashDumps

            var doCache = Assert.Single(scanResults, r => r.CategoryName == "Delivery Optimization Cache");
            Assert.False(doCache.IsSelected);
            Assert.True(doCache.RequiresExplicitSelection);

            var crashDumps = Assert.Single(scanResults, r => r.CategoryName == "Application Crash Dumps");
            Assert.False(crashDumps.IsSelected);
            Assert.True(crashDumps.RequiresExplicitSelection);

            long totalBytes = scanResults.Sum(r => r.BytesTotal);
            Assert.True(totalBytes >= 0);
        }

        [Fact]
        public void GameProfileCommand_AddsDeletesAndPersistsProfiles()
        {
            WithTestDirectory(directory =>
            {
                var repo = new GameProfileRepository(directory);
                var profile = new GameProfile { Name = "IntegrationTestProfile", ProcessName = "integration_test", AutoBoost = true };
                repo.AddOrUpdateProfile(profile);

                var reloaded = new GameProfileRepository(directory);
                var retrieved = reloaded.FindByProcessName(profile.ProcessName);
                Assert.NotNull(retrieved);
                Assert.Equal(profile.Id, retrieved.Id);
                Assert.True(retrieved.AutoBoost);
                retrieved.AutoBoost = false;
                reloaded.AddOrUpdateProfile(retrieved);

                var updated = new GameProfileRepository(directory);
                Assert.False(updated.FindByProcessName(profile.ProcessName)!.AutoBoost);
                updated.DeleteProfile(profile.Id);
                Assert.Null(new GameProfileRepository(directory).FindByProcessName(profile.ProcessName));
            });
        }

        [Fact]
        public void SettingsCommand_SavesAndLoadsConfigurationAccurately()
        {
            WithTestDirectory(directory =>
            {
                var path = Path.Combine(directory, "config.json");
                ConfigurationManager.WriteFile(path, new AppConfig
                {
                    Language = "en-US",
                    EnableAutoBoost = true,
                    EnableAutoRestore = false,
                    EnableCoreParkingOptimization = true
                });

                var reloaded = ConfigurationManager.ReadFile(path);
                Assert.NotNull(reloaded);
                Assert.Equal("en-US", reloaded.Language);
                Assert.True(reloaded.EnableAutoBoost);
                Assert.False(reloaded.EnableAutoRestore);
                Assert.True(reloaded.EnableCoreParkingOptimization);
                Assert.Single(Directory.EnumerateFiles(directory));
            });
        }

        private static void WithTestDirectory(Action<string> test)
        {
            var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
                "veloce-config-" + Guid.NewGuid().ToString("N")));
            try { test(directory.FullName); }
            finally { directory.Delete(recursive: true); }
        }
    }
}
