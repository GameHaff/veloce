using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Configuration;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.Core.State;
using Veloce.GameDetection;
using Veloce.GameDetection.Discovery;
using Veloce.Management;
using Veloce.Optimization;
using Xunit;

namespace Veloce.Tests
{
    /// <summary>Pure logic tests that do not touch real system settings.</summary>
    public class CoreLogicTests
    {
        private sealed class RecordingOptimizer : IOptimizer
        {
            public RecordingOptimizer(string id, OptimizationRiskLevel risk)
            {
                Id = id;
                RiskLevel = risk;
            }

            public string Id { get; }
            public string Name => Id;
            public string Description => Id;
            public OptimizationRiskLevel RiskLevel { get; }
            public int ApplyCount { get; private set; }

            public bool IsSupported() => true;
            public Task<string> QueryCurrentValueAsync() => Task.FromResult("n/a");

            public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
            {
                ApplyCount++;
                return Task.FromResult(new OptimizationResult { OptimizerName = Id, Status = OptimizerStatus.Skipped, Message = "noop" });
            }

            public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot) =>
                Task.FromResult(new OptimizationResult { OptimizerName = Id, Status = OptimizerStatus.Skipped });
        }

        private sealed class InMemorySnapshotEngine : SnapshotEngine
        {
            public override bool SaveSnapshot(SnapshotRecord snapshot)
            {
                snapshot.IsPersisted = true;
                return true;
            }
        }

        [Fact]
        public async Task BoostEngine_RespectsRegistryToggleAndProfileRiskPolicy()
        {
            var config = ConfigurationManager.Current;
            bool original = config.EnableRegistryOptimization;
            try
            {
                config.EnableRegistryOptimization = false;
                var registry = new RecordingOptimizer("Registry", OptimizationRiskLevel.Advanced);
                var experimental = new RecordingOptimizer("Custom", OptimizationRiskLevel.Experimental);
                var engine = new BoostEngine(new InMemorySnapshotEngine(), new IOptimizer[] { registry, experimental });

                await engine.BoostAsync("T", "t", PerformanceProfileType.Gaming);
                Assert.Equal(0, registry.ApplyCount);      // disabled in settings
                Assert.Equal(1, experimental.ApplyCount);  // allowed in Gaming

                await engine.BoostAsync("T", "t", PerformanceProfileType.Safe);
                Assert.Equal(1, experimental.ApplyCount);  // Safe profile only runs Safe optimizers
            }
            finally
            {
                config.EnableRegistryOptimization = original;
            }
        }

        [Fact]
        public void StateMachine_AllowsManualRestoreFromIdleAndBoostAfterRecovery()
        {
            var sm = new VeloceStateMachine();
            Assert.True(sm.TransitionTo(OptimizationState.Restoring));
            Assert.True(sm.TransitionTo(OptimizationState.Restored));
            Assert.True(sm.TransitionTo(OptimizationState.Idle));

            Assert.True(sm.TransitionTo(OptimizationState.RecoveryRequired));
            Assert.True(sm.TransitionTo(OptimizationState.Snapshotting, "Game"));
            Assert.Equal(OptimizationState.Snapshotting, sm.CurrentState);
        }

        [Fact]
        public void RiotScanner_ParsesProductInstallPath()
        {
            string yaml = "product_install_full_path: \"D:/Riot Games/VALORANT/live\"\nproduct_install_root: \"D:/Riot Games\"\n";
            string? path = RiotGamesScanner.ParseInstallPath(yaml);
            Assert.Equal("D:/Riot Games/VALORANT/live".Replace('/', Path.DirectorySeparatorChar), path);
            Assert.Null(RiotGamesScanner.ParseInstallPath("other_key: 1"));
        }

        [Fact]
        public void DebloatParser_SkipsFrameworksAndMarksNonRemovablePackages()
        {
            string output = string.Join("\n",
                "Microsoft.BingWeather\tMicrosoft.BingWeather_4.53.0_x64__8wekyb3d8bbwe\tCN=Microsoft Corporation, O=Microsoft Corporation\tFalse\tFalse",
                "Microsoft.VCLibs.140.00\tMicrosoft.VCLibs.140.00_14.0_x64__8wekyb3d8bbwe\tCN=Microsoft Corporation\tTrue\tFalse",
                "Contoso.Tool\tContoso.Tool_1.0.0.0_x64__abc\tCN=Contoso Ltd, O=Contoso\tFalse\tTrue",
                "broken line without tabs");

            var list = DebloatManager.ParsePackageList(output);

            Assert.Equal(2, list.Count);
            Assert.DoesNotContain(list, p => p.Name.StartsWith("Microsoft.VCLibs"));
            var contoso = list.Single(p => p.Name == "Contoso.Tool");
            Assert.True(contoso.IsProtected);
            Assert.False(contoso.IsRemovable);
            Assert.Equal("Contoso Ltd", contoso.Publisher);
        }

        [Fact]
        public void GameDetection_ExecutableMatch_HandlesLauncherStubsAndUnknownPaths()
        {
            string dir = Path.Combine(Path.GetTempPath(), "Veloce_MatchTest_" + Guid.NewGuid().ToString("N"));
            string stub = Path.Combine(dir, "Game.exe");
            Directory.CreateDirectory(dir);
            File.WriteAllText(stub, "stub");
            try
            {
                var profile = new GameProfile { ExecutablePath = stub, InstallationDirectory = dir, ProcessName = "Game-Shipping" };

                Assert.True(GameDetectionEngine.IsExecutableMatch(profile, null));
                Assert.True(GameDetectionEngine.IsExecutableMatch(profile, stub));
                Assert.True(GameDetectionEngine.IsExecutableMatch(profile, Path.Combine(dir, "Binaries", "Win64", "Game-Shipping.exe")));
                Assert.False(GameDetectionEngine.IsExecutableMatch(profile, Path.Combine(Path.GetTempPath(), "Other", "Game-Shipping.exe")));

                var missing = new GameProfile { ExecutablePath = Path.Combine(dir, "missing.exe") };
                Assert.True(GameDetectionEngine.IsExecutableMatch(missing, Path.Combine(Path.GetTempPath(), "x.exe")));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void Logger_KeepsRecentEntriesInMemory()
        {
            string marker = "logic-test-" + Guid.NewGuid().ToString("N");
            LogEntry? raised = null;
            void Handler(LogEntry e) { if (e.Message == marker) raised = e; }

            Logger.LogAdded += Handler;
            try
            {
                Logger.Info(marker, "Test");
            }
            finally
            {
                Logger.LogAdded -= Handler;
            }

            Assert.NotNull(raised);
            Assert.Contains(Logger.GetRecentEntries(), e => e.Message == marker);
        }
    }
}
