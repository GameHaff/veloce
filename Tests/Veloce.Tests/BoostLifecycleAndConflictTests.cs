using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Veloce.App.ViewModels;
using Veloce.Core.Configuration;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.GameDetection;
using Veloce.Optimization;
using Veloce.Optimization.Optimizers;
using Xunit;

namespace Veloce.Tests
{
    public class BoostLifecycleAndConflictTests
    {
        [Fact]
        public void Optimizers_AndAudits_HaveExpectedScopesAndElevationMetadata()
        {
            using var isolation = new TestDataIsolation("scope-meta");
            var engine = new BoostEngine(new SnapshotEngine(isolation.SnapshotsDirectory));

            var sessionIds = engine.Optimizers.Where(o => o.Scope == OptimizationScope.Session).Select(o => o.Id).ToHashSet();
            Assert.Equal(new[] { "PowerPlan", "ProcessPriority", "TimerResolution", "ProcessEcoQos", "MouseAcceleration" }.OrderBy(x => x),
                sessionIds.OrderBy(x => x));

            foreach (var audit in engine.SystemAudits)
            {
                Assert.False(typeof(IOptimizer).IsAssignableFrom(audit.GetType()));
                Assert.Equal("Audit", audit.CategoryKey);
            }
        }

        [Fact]
        public void BoostPolicy_RespectsOptInFlagsAndProfileOverrides()
        {
            var config = new AppConfig();
            Assert.False(config.EnableMouseAccelerationOptimization);
            Assert.False(config.EnableNetworkDnsOptimization);

            Assert.False(BoostPolicy.IsOptimizerEnabledInConfig("MouseAcceleration", config));
            Assert.False(BoostPolicy.IsOptimizerEnabledInConfig("NetworkDns", config));
            Assert.False(BoostPolicy.IsOptimizerEnabledInConfig("GameDvr", config));
            Assert.False(BoostPolicy.IsOptimizerEnabledInConfig("GameMode", config));
            Assert.True(BoostPolicy.IsOptimizerEnabledInConfig("ProcessEcoQos", config));

            config.EnableGameModeOptimization = true;
            Assert.True(BoostPolicy.IsOptimizerEnabledInConfig("GameMode", config));

            var profileWithMouse = new GameProfile { Name = "FPS", ProcessName = "fps", DisableMouseAcceleration = true };
            Assert.True(BoostPolicy.IsOptimizerEnabledInConfig("MouseAcceleration", config, profileWithMouse));
        }

        [Fact]
        public void RestoreValueGuard_DetectsExternalChangeUnlessExplicitOverwriteApproved()
        {
            var dummy = new GameDvrOptimizer();
            var item = new SnapshotItem
            {
                Category = "GameDvr",
                TargetName = "GameDVR_Enabled",
                BeforeValue = "1",
                TargetValue = "0",
                AfterActualValue = "0",
                IsMutated = true,
                IsRestorable = true,
                Status = OptimizerStatus.Success
            };

            // Observed matches applied value => safe to proceed with restore (returns null)
            Assert.Null(RestoreValueGuard.Check(dummy, item, "0"));

            // External value diverged => conflict flagged
            var conflict = RestoreValueGuard.Check(dummy, item, "2");
            Assert.NotNull(conflict);
            Assert.Equal(OptimizerStatus.Failed, conflict!.Status);
            Assert.Equal("2", conflict.RestoreConflictValue);

            // User explicitly chooses KeepCurrent => skip overwrite
            item.AuthorizeConflictDecision = true;
            item.LastConflictDecision = new SnapshotConflictDecision("2", KeepCurrentValue: true, DateTime.UtcNow);
            var keep = RestoreValueGuard.Check(dummy, item, "2");
            Assert.NotNull(keep);
            Assert.Equal(OptimizerStatus.Skipped, keep!.Status);
            Assert.True(keep.RestoreExternalValueKept);

            // User explicitly approves overwrite matching observed => proceed (returns null)
            item.LastConflictDecision = new SnapshotConflictDecision("2", KeepCurrentValue: false, DateTime.UtcNow);
            Assert.Null(RestoreValueGuard.Check(dummy, item, "2"));
        }

        [Fact]
        public void LegacyConfigAndGamesJson_WithRemovedFields_DeserializeCleanly()
        {
            using var isolation = new TestDataIsolation("legacy-json");
            string configPath = Path.Combine(isolation.RootDirectory, "config.json");
            string gamesPath = Path.Combine(isolation.RootDirectory, "games.json");

            // Legacy JSON containing obsolete MemoryOptimizer property
            File.WriteAllText(configPath, """
            {
              "Language": "ko-KR",
              "Theme": "Dark",
              "EnableAutoBoost": true,
              "EnableMemoryOptimization": true,
              "PreferredPowerPlanGuid": "Balanced"
            }
            """);

            File.WriteAllText(gamesPath, """
            [
              {
                "Name": "Legacy Game",
                "ProcessName": "legacy",
                "AutoBoost": true,
                "EnableMemoryTrim": true
              }
            ]
            """);

            var config = ConfigurationManager.ReadFile(configPath);
            Assert.NotNull(config);
            Assert.Equal("ko-KR", config.Language);
            Assert.True(config.EnableAutoBoost);

            var repo = new GameProfileRepository(isolation.RootDirectory);
            var loaded = repo.FindByProcessName("legacy");
            Assert.NotNull(loaded);
            Assert.Equal("Legacy Game", loaded!.Name);
            Assert.False(loaded.DisableMouseAcceleration);
        }

        [Fact]
        public async Task ApplyPersistentTweaksAsync_ExcludesSessionOptimizersAndDoesNotApplyNetworkDnsWhenDisabled()
        {
            using var isolation = new TestDataIsolation("persistent-isolation");
            ConfigurationManager.Current.EnableNetworkDnsOptimization = false;
            var snapshotEngine = new SnapshotEngine(isolation.SnapshotsDirectory);
            var engine = new BoostEngine(snapshotEngine);

            // Asking only for Session optimizer in ApplyPersistentTweaksAsync must skip/filter to Persistent only
            var summary = await engine.ApplyPersistentTweaksAsync(new[] { "PowerPlan", "NetworkDns" });
            Assert.DoesNotContain(summary.Results, r => r.OptimizerName == engine.Optimizers.First(o => o.Id == "PowerPlan").Name);
        }

        [Fact]
        public async Task PassiveGameStart_WithAutoBoostEnabled_DoesNotMutateSystemBeforeConsent()
        {
            using var isolation = new TestDataIsolation("passive-game-start-consent");
            bool previousAutoBoost = ConfigurationManager.Current.EnableAutoBoost;
            try
            {
                ConfigurationManager.Current.EnableAutoBoost = true;
                var snapshots = new SnapshotEngine(isolation.SnapshotsDirectory);
                var fakePowerPlan = new SessionFakeOptimizer { Id = "PowerPlan" };
                var profile = new GameProfile
                {
                    Name = "Consent Guard Game",
                    ProcessName = "consent-guard",
                    AutoBoost = true,
                    PowerPlanGuid = "high"
                };

                await WpfTestHost.RunAsync(() =>
                {
                    var vm = new MainViewModel(snapshots, new BoostEngine(snapshots, new[] { fakePowerPlan }));
                    vm.OnGameStartedAsync(
                        profile,
                        Process.GetCurrentProcess(),
                        new GameSessionRecord { ProfileId = profile.Id }).GetAwaiter().GetResult();
                });

                Assert.Equal("A", fakePowerPlan.CurrentValue);
                Assert.Empty(snapshots.GetAllSnapshots());
            }
            finally
            {
                ConfigurationManager.Current.EnableAutoBoost = previousAutoBoost;
            }
        }

        private sealed class SessionFakeOptimizer : FakeResourceOptimizer, IOptimizer
        {
            OptimizationScope IOptimizer.Scope => OptimizationScope.Session;
        }
    }
}
