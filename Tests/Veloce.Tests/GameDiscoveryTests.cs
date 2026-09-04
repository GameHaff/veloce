using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.GameDetection;
using Veloce.GameDetection.Discovery;
using Xunit;

namespace Veloce.Tests
{
    public class GameDiscoveryTests : IsolatedTest
    {
        [Fact]
        public async Task GameDiscoveryEngine_ExecutesAllScannersWithoutExceptions()
        {
            string executable = Path.Combine(StorageRoot, "fixture.exe");
            File.WriteAllText(executable, "fixture");
            var scanner = new FakeGameScanner(executable);
            var engine = new GameDiscoveryEngine(new IGameScanner[] { scanner });
            var discovered = await engine.DiscoverAllGamesAsync();

            Assert.NotNull(discovered);
            Assert.Single(discovered);
            Assert.Equal(1, scanner.ScanCalls);
            foreach (var game in discovered)
            {
                Assert.False(string.IsNullOrEmpty(game.Name));
                Assert.False(string.IsNullOrEmpty(game.ExecutablePath));
                Assert.True(File.Exists(game.ExecutablePath));
                Assert.Equal("AutoDiscovered", game.DiscoverySource);
            }
        }

        [Fact]
        public void GameDiscoveryEngine_MergeDiscovered_PreservesManualProfilesAndUserPreferences()
        {
            string executable = Path.Combine(StorageRoot, "fixture.exe");
            File.WriteAllText(executable, "fixture");
            var scanner = new FakeGameScanner(executable);
            var engine = new GameDiscoveryEngine(new IGameScanner[] { scanner });
            var repo = new GameProfileRepository(StorageRoot);

            string testPath = Path.Combine(StorageRoot, "Veloce_Discovery_MockGame.exe");
            File.WriteAllText(testPath, "mock binary");

            try
            {
                // 1. Manually add profile
                var manualProfile = new GameProfile
                {
                    Name = "My Custom Game",
                    ExecutablePath = testPath,
                    ProcessName = "Veloce_Discovery_MockGame",
                    Launcher = "Manual",
                    DiscoverySource = "Manual",
                    Priority = ProcessPriorityLevel.AboveNormal,
                    AutoBoost = false
                };
                repo.AddOrUpdateProfile(manualProfile);

                // 2. Discover same game from Steam scanner
                var discovered = new List<GameProfile>
                {
                    new GameProfile
                    {
                        Name = "My Custom Game on Steam",
                        ExecutablePath = testPath,
                        ProcessName = "Veloce_Discovery_MockGame",
                        Launcher = "Steam",
                        DiscoverySource = "AutoDiscovered",
                        Priority = ProcessPriorityLevel.High,
                        AutoBoost = true
                    }
                };

                engine.MergeDiscoveredIntoRepository(discovered, repo);

                var merged = repo.FindByProcessName("Veloce_Discovery_MockGame");
                Assert.NotNull(merged);
                // User-configured priority and AutoBoost should be preserved
                Assert.Equal(ProcessPriorityLevel.AboveNormal, merged.Priority);
                Assert.False(merged.AutoBoost);
                // Launcher updated to Steam
                Assert.Equal("Steam", merged.Launcher);
                Assert.Equal("AutoDiscovered", merged.DiscoverySource);

                repo.DeleteProfile(manualProfile.Id);
            }
            finally
            {
                if (File.Exists(testPath)) File.Delete(testPath);
            }
        }

        [Fact]
        public void GameProfile_IsExecutableFound_DynamicallyDetectsMissingFiles()
        {
            string missingPath = Path.Combine(StorageRoot, "missing.exe");
            var profile = new GameProfile
            {
                Name = "Missing Game",
                ExecutablePath = missingPath,
                ProcessName = "FakeGame_12345"
            };

            Assert.False(profile.IsExecutableFound);

            // Valid file check
            string validPath = typeof(GameProfile).Assembly.Location;
            profile.ExecutablePath = validPath;
            Assert.True(profile.IsExecutableFound);
        }

        [Fact]
        public void GameProfile_DiscoveryBadge_FormatsCorrectly()
        {
            var loc = Veloce.Core.Localization.LocalizationManager.Instance;
            loc.CurrentLanguage = "en-US";

            var autoGame = new GameProfile
            {
                Name = "MapleStory",
                Launcher = "Nexon",
                DiscoverySource = "AutoDiscovered"
            };
            Assert.Equal("AUTO DISCOVERED · NEXON", autoGame.DiscoveryBadge);

            loc.CurrentLanguage = "ko-KR";
            Assert.Equal("자동 검색됨 · NEXON", autoGame.DiscoveryBadge);

            var manualGame = new GameProfile
            {
                Name = "CustomGame",
                Launcher = "Manual",
                DiscoverySource = "Manual"
            };
            loc.CurrentLanguage = "en-US";
            Assert.Equal("MANUAL", manualGame.DiscoveryBadge);

            loc.CurrentLanguage = "ko-KR";
            Assert.Equal("직접 추가", manualGame.DiscoveryBadge);
        }
    }
}
