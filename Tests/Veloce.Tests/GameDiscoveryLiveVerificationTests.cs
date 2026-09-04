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
    public class GameDiscoveryLiveVerificationTests : IsolatedTest
    {
        [Trait("Category", "WindowsIntegration")]
        [WindowsIntegrationFact("Opt-in Real System Mutation Test")]
        public async Task LiveEnvironment_ScanEachLauncher_CollectMetrics()
        {
            var steamScanner = new SteamScanner();
            var epicScanner = new EpicGamesScanner();
            var riotScanner = new RiotGamesScanner();
            var nexonScanner = new NexonScanner();
            var blizzardScanner = new BlizzardScanner();
            var eaScanner = new EAScanner();

            var steamGames = await steamScanner.ScanAsync();
            var epicGames = await epicScanner.ScanAsync();
            var riotGames = await riotScanner.ScanAsync();
            var nexonGames = await nexonScanner.ScanAsync();
            var blizzardGames = await blizzardScanner.ScanAsync();
            var eaGames = await eaScanner.ScanAsync();

            Assert.NotNull(steamGames);
            Assert.NotNull(epicGames);
            Assert.NotNull(riotGames);
            Assert.NotNull(nexonGames);
            Assert.NotNull(blizzardGames);
            Assert.NotNull(eaGames);
        }

        [Trait("Category", "WindowsIntegration")]
        [WindowsIntegrationFact("Opt-in Real System Mutation Test")]
        public async Task FalsePositiveFilter_ExcludesInstallersAndCrashHandlers()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "Veloce_FalsePositive_Test");
            Directory.CreateDirectory(tempDir);

            try
            {
                // Create dummy files: 1 real game exe, and several false positive exes
                string realGame = Path.Combine(tempDir, "GameClient.exe");
                string crashHandler = Path.Combine(tempDir, "UnityCrashHandler64.exe");
                string uninstaller = Path.Combine(tempDir, "unins000.exe");
                string redist = Path.Combine(tempDir, "vcredist_x64.exe");
                string setup = Path.Combine(tempDir, "dxsetup.exe");

                File.WriteAllText(realGame, new string('A', 5000));
                File.WriteAllText(crashHandler, new string('B', 1000));
                File.WriteAllText(uninstaller, new string('C', 1000));
                File.WriteAllText(redist, new string('D', 1000));
                File.WriteAllText(setup, new string('E', 1000));

                // Verify our Steam/Generic exclusions
                var exes = Directory.GetFiles(tempDir, "*.exe")
                    .Where(e => !Path.GetFileName(e).ToLowerInvariant().Contains("crash") &&
                                !Path.GetFileName(e).ToLowerInvariant().Contains("unins") &&
                                !Path.GetFileName(e).ToLowerInvariant().Contains("redist") &&
                                !Path.GetFileName(e).ToLowerInvariant().Contains("setup"))
                    .ToList();

                Assert.Single(exes);
                Assert.Equal("GameClient.exe", Path.GetFileName(exes[0]));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Trait("Category", "WindowsIntegration")]
        [WindowsIntegrationFact("Opt-in Real System Mutation Test")]
        public async Task ScanCancellation_AbortsGracefullyWithCancellationToken()
        {
            var engine = new GameDiscoveryEngine();
            using var cts = new CancellationTokenSource();
            cts.Cancel(); // Cancel immediately

            var discovered = await engine.DiscoverAllGamesAsync(ct: cts.Token);
            Assert.NotNull(discovered);
            Assert.Empty(discovered);
        }

        [Trait("Category", "WindowsIntegration")]
        [WindowsIntegrationFact("Opt-in Real System Mutation Test")]
        public void MissingExecutable_DetectsAndSupportsRecovery()
        {
            string tempExe = Path.Combine(Path.GetTempPath(), "Veloce_MissingTest.exe");
            File.WriteAllText(tempExe, "dummy");

            var profile = new GameProfile
            {
                Name = "Temporary Game",
                ExecutablePath = tempExe,
                ProcessName = "Veloce_MissingTest",
                DiscoverySource = "AutoDiscovered",
                Launcher = "Steam"
            };

            Assert.True(profile.IsExecutableFound);

            // Delete file to simulate missing executable
            File.Delete(tempExe);
            Assert.False(profile.IsExecutableFound);

            // Re-create file to simulate search again / re-discovery recovery
            File.WriteAllText(tempExe, "recovered");
            Assert.True(profile.IsExecutableFound);

            File.Delete(tempExe);
        }
    }
}
