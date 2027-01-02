using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Veloce.App.Cli;
using Veloce.Core.Configuration;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
using Veloce.GameDetection;
using Xunit;

namespace Veloce.Tests
{
    public class PresetAndHeadlessCliTests
    {
        [Fact]
        public void PresetExport_Preview_AndImport_StripsLocalPathsAndMatchesByExecutableName()
        {
            using var isolation = new TestDataIsolation("preset-roundtrip");
            string presetPath = Path.Combine(isolation.RootDirectory, "test.veloce-preset.json");

            var sourceConfig = new AppConfig
            {
                EnableAutoBoost = false,
                EnableGameDvrOptimization = true,
                EnableCopilotControl = true,
                EnableNetworkDnsOptimization = true,
                PreferredDnsPreset = "Quad9",
                Theme = "Light"
            };
            var sourceGames = new List<GameProfile>
            {
                new()
                {
                    Name = "Valorant",
                    ProcessName = "VALORANT-Win64-Shipping",
                    ExecutablePath = @"D:\Secret\UserFolder\Riot Games\VALORANT\live\ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe",
                    AutoBoost = true,
                    Priority = ProcessPriorityLevel.High,
                    DisableMouseAcceleration = true
                }
            };

            PresetService.ExportPreset(presetPath, sourceConfig, sourceGames);
            Assert.True(File.Exists(presetPath));

            string rawJson = File.ReadAllText(presetPath);
            Assert.DoesNotContain(@"D:\Secret\UserFolder", rawJson, StringComparison.OrdinalIgnoreCase);

            var exportedPkg = JsonSerializer.Deserialize<VelocePresetPackage>(rawJson)!;
            var exportedTemplate = Assert.Single(exportedPkg.GameTemplates);
            Assert.Equal("VALORANT-Win64-Shipping.exe", exportedTemplate.ExecutableFileName);

            var targetConfig = new AppConfig { Theme = "Dark", PreferredDnsPreset = "Cloudflare" };
            var targetGames = new List<GameProfile>
            {
                new()
                {
                    Name = "Valorant",
                    ProcessName = "VALORANT-Win64-Shipping",
                    ExecutablePath = @"E:\OtherDrive\VALORANT-Win64-Shipping.exe",
                    AutoBoost = false,
                    Priority = ProcessPriorityLevel.Normal,
                    DisableMouseAcceleration = false
                }
            };

            var preview = PresetService.PreviewImport(presetPath, targetConfig, targetGames);
            Assert.True(preview.HasChanges);
            Assert.Equal(1, preview.MatchedGamesCount);
            Assert.DoesNotContain(preview.Changes, c => c.Field == "PreferredDnsPreset");
            Assert.Contains(preview.Changes, c => c.Field == "Game:Valorant");

            var updated = PresetService.ApplyImport(preview, targetConfig, targetGames);
            Assert.Single(updated);
            Assert.Equal("Cloudflare", targetConfig.PreferredDnsPreset);
            Assert.Equal("Light", targetConfig.Theme);
            Assert.False(targetConfig.EnableNetworkDnsOptimization);
            Assert.True(updated[0].AutoBoost);
            Assert.True(updated[0].DisableMouseAcceleration);
            Assert.Equal(ProcessPriorityLevel.High, updated[0].Priority);
        }

        [Fact]
        public void PresetImport_RejectsUnsupportedSchemaAndOversizedFile()
        {
            using var isolation = new TestDataIsolation("preset-reject");
            string badSchemaPath = Path.Combine(isolation.RootDirectory, "bad-schema.veloce-preset.json");
            File.WriteAllText(badSchemaPath, """{ "SchemaVersion": 999 }""");

            Assert.Throws<InvalidDataException>(() =>
                PresetService.PreviewImport(badSchemaPath, new AppConfig(), Array.Empty<GameProfile>()));

            string hugePath = Path.Combine(isolation.RootDirectory, "huge.veloce-preset.json");
            File.WriteAllText(hugePath, new string(' ', (int)PresetService.MaxPresetFileBytes + 16));

            Assert.Throws<InvalidDataException>(() =>
                PresetService.PreviewImport(hugePath, new AppConfig(), Array.Empty<GameProfile>()));

            string zeroSchemaPath = Path.Combine(isolation.RootDirectory, "zero-schema.veloce-preset.json");
            File.WriteAllText(zeroSchemaPath, """{ "SchemaVersion": 0 }""");
            Assert.Throws<InvalidDataException>(() =>
                PresetService.PreviewImport(zeroSchemaPath, new AppConfig(), Array.Empty<GameProfile>()));
        }

        [Fact]
        public void PresetImport_MigratesSchemaVersion1ToLatestAndPreservesSettings()
        {
            using var isolation = new TestDataIsolation("preset-migrate-v1");
            string legacyPath = Path.Combine(isolation.RootDirectory, "legacy-v1.veloce-preset.json");
            File.WriteAllText(legacyPath, """
                {
                  "SchemaVersion": 1,
                  "AppVersion": "2.0.0",
                  "PreferredDnsPreset": "Google",
                  "Config": {
                    "Theme": "Light",
                    "EnableGameDvrOptimization": true,
                    "PreferredDnsPreset": "Google",
                    "AutoCaptureDelaySeconds": 0
                  },
                  "GameTemplates": []
                }
                """);

            var targetConfig = new AppConfig { Theme = "Dark", PreferredDnsPreset = "Cloudflare" };
            var preview = PresetService.PreviewImport(legacyPath, targetConfig, Array.Empty<GameProfile>());

            Assert.Equal(1, preview.OriginalSchemaVersion);
            Assert.True(preview.WasMigrated);
            Assert.Equal(PresetService.SupportedSchemaVersion, preview.Package.SchemaVersion);
            Assert.Equal(60, preview.Package.Config.AutoCaptureDelaySeconds);
            Assert.Equal(string.Empty, preview.Package.Config.PresentMonPath);

            PresetService.ApplyImport(preview, targetConfig, Array.Empty<GameProfile>());
            Assert.Equal("Light", targetConfig.Theme);
            Assert.Equal("Cloudflare", targetConfig.PreferredDnsPreset);
            Assert.True(targetConfig.EnableGameDvrOptimization);
        }

        [Fact]
        public async Task HeadlessCliRunner_ExecutesStatusExportImportAndRestoreAll_Isolated()
        {
            using var isolation = new TestDataIsolation("cli-runner");
            Assert.True(HeadlessCliRunner.IsHeadlessCommand(new[] { "--status" }));
            Assert.True(HeadlessCliRunner.IsHeadlessCommand(new[] { "--restore-all" }));
            Assert.True(HeadlessCliRunner.IsHeadlessCommand(new[] { "--export-preset", "out.json" }));
            Assert.True(HeadlessCliRunner.IsHeadlessCommand(new[] { "--import-preset", "in.json" }));
            Assert.False(HeadlessCliRunner.IsHeadlessCommand(Array.Empty<string>()));

            var snapshotEngine = new SnapshotEngine(isolation.SnapshotsDirectory);
            var gameRepo = new GameProfileRepository(isolation.RootDirectory);

            // 1. --status on clean store
            using var statusOut = new StringWriter();
            int statusCode = await HeadlessCliRunner.ExecuteAsync(new[] { "--status" }, statusOut, snapshotEngine, gameRepo: gameRepo);
            Assert.Equal(0, statusCode);
            using (var doc = JsonDocument.Parse(statusOut.ToString()))
            {
                Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("status", doc.RootElement.GetProperty("command").GetString());
                Assert.Equal(0, doc.RootElement.GetProperty("totalSnapshots").GetInt32());
            }

            // 2. --export-preset and --import-preset roundtrip
            string cliPresetPath = Path.Combine(isolation.RootDirectory, "cli.veloce-preset.json");
            using var exportOut = new StringWriter();
            int exportCode = await HeadlessCliRunner.ExecuteAsync(
                new[] { "--export-preset", cliPresetPath }, exportOut, snapshotEngine, gameRepo: gameRepo);
            Assert.Equal(0, exportCode);
            Assert.True(File.Exists(cliPresetPath));

            using var importOut = new StringWriter();
            int importCode = await HeadlessCliRunner.ExecuteAsync(
                new[] { "--import-preset", cliPresetPath }, importOut, snapshotEngine, gameRepo: gameRepo);
            Assert.Equal(0, importCode);

            // 3. --restore-all on empty store
            using var restoreOut = new StringWriter();
            int restoreCode = await HeadlessCliRunner.ExecuteAsync(
                new[] { "--restore-all" }, restoreOut, snapshotEngine, gameRepo: gameRepo);
            Assert.Equal(0, restoreCode);
            using (var doc = JsonDocument.Parse(restoreOut.ToString()))
            {
                Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal(0, doc.RootElement.GetProperty("processed").GetInt32());
            }
        }

        [Fact]
        public void PresetPreviewAndImport_DetectsAllAssignedSettingsAndGamePowerPlanGuid()
        {
            using var isolation = new TestDataIsolation("preset-diff-all");

            // 1. Settings only differing in HAGS, notifications, timer resolution, battery priority, and monitoring interval
            string settingsPresetPath = Path.Combine(isolation.RootDirectory, "settings-diff.veloce-preset.json");
            var baseConfig = new AppConfig();
            var modifiedConfig = new AppConfig
            {
                EnableNotifications = !baseConfig.EnableNotifications,
                EnableHagsOptimization = !baseConfig.EnableHagsOptimization,
                EnableTimerResolutionOptimization = !baseConfig.EnableTimerResolutionOptimization,
                KeepNormalPriorityOnBattery = !baseConfig.KeepNormalPriorityOnBattery,
                HardwareMonitoringIntervalMs = baseConfig.HardwareMonitoringIntervalMs + 1000
            };

            PresetService.ExportPreset(settingsPresetPath, modifiedConfig, Array.Empty<GameProfile>());
            var settingsPreview = PresetService.PreviewImport(settingsPresetPath, new AppConfig(), Array.Empty<GameProfile>());
            Assert.True(settingsPreview.HasChanges);
            Assert.Contains(settingsPreview.Changes, c => c.Field == "EnableNotifications");
            Assert.Contains(settingsPreview.Changes, c => c.Field == "EnableHagsOptimization");
            Assert.Contains(settingsPreview.Changes, c => c.Field == "EnableTimerResolutionOptimization");
            Assert.Contains(settingsPreview.Changes, c => c.Field == "KeepNormalPriorityOnBattery");
            Assert.Contains(settingsPreview.Changes, c => c.Field == "HardwareMonitoringIntervalMs");

            var importedConfig = new AppConfig();
            PresetService.ApplyImport(settingsPreview, importedConfig, Array.Empty<GameProfile>());
            Assert.Equal(modifiedConfig.EnableNotifications, importedConfig.EnableNotifications);
            Assert.Equal(modifiedConfig.EnableHagsOptimization, importedConfig.EnableHagsOptimization);
            Assert.Equal(modifiedConfig.EnableTimerResolutionOptimization, importedConfig.EnableTimerResolutionOptimization);
            Assert.Equal(modifiedConfig.KeepNormalPriorityOnBattery, importedConfig.KeepNormalPriorityOnBattery);
            Assert.Equal(modifiedConfig.HardwareMonitoringIntervalMs, importedConfig.HardwareMonitoringIntervalMs);

            // 2. Game template only differing in PowerPlanGuid
            const string highPerfPlanGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
            string gamePresetPath = Path.Combine(isolation.RootDirectory, "game-powerplan.veloce-preset.json");
            var sourceGame = new GameProfile
            {
                Name = "Apex Legends",
                ProcessName = "r5apex",
                ExecutablePath = @"C:\Games\Apex\r5apex.exe",
                PowerPlanGuid = highPerfPlanGuid
            };
            PresetService.ExportPreset(gamePresetPath, new AppConfig(), new[] { sourceGame });

            var localGame = new GameProfile
            {
                Name = "Apex Legends",
                ProcessName = "r5apex",
                ExecutablePath = @"D:\SteamLibrary\Apex\r5apex.exe",
                PowerPlanGuid = GameProfile.KeepCurrentPowerPlan
            };
            var gamePreview = PresetService.PreviewImport(gamePresetPath, new AppConfig(), new[] { localGame });
            Assert.True(gamePreview.HasChanges);
            Assert.Contains(gamePreview.Changes, c =>
                c.Field == "Game:Apex Legends" &&
                c.AfterValue.Contains(highPerfPlanGuid, StringComparison.OrdinalIgnoreCase));

            var updatedGames = PresetService.ApplyImport(gamePreview, new AppConfig(), new[] { localGame });
            Assert.Single(updatedGames);
            Assert.Equal(highPerfPlanGuid, localGame.PowerPlanGuid);
        }

        [Fact]
        public async Task HeadlessCliRunner_AcceptsAppLauncherFlagsAroundCommands_AndRejectsExtraArgs()
        {
            using var isolation = new TestDataIsolation("cli-flags");
            var snapshotEngine = new SnapshotEngine(isolation.SnapshotsDirectory);
            var gameRepo = new GameProfileRepository(isolation.RootDirectory);

            using var statusOut = new StringWriter();
            int statusCode = await HeadlessCliRunner.ExecuteAsync(
                new[] { "--console", "--status" }, statusOut, snapshotEngine, gameRepo: gameRepo);
            Assert.Equal(0, statusCode);
            using (var doc = JsonDocument.Parse(statusOut.ToString()))
            {
                Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("status", doc.RootElement.GetProperty("command").GetString());
            }

            using var restoreOut = new StringWriter();
            int restoreCode = await HeadlessCliRunner.ExecuteAsync(
                new[] { "--safe-mode", "--restore-all" }, restoreOut, snapshotEngine, gameRepo: gameRepo);
            Assert.Equal(0, restoreCode);

            using var badOut = new StringWriter();
            int badCode = await HeadlessCliRunner.ExecuteAsync(
                new[] { "--status", "unexpected" }, badOut, snapshotEngine, gameRepo: gameRepo);
            Assert.Equal(2, badCode);
        }
    }
}
