using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Veloce.Core.Configuration;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Snapshot;
using Veloce.Core.SystemInfo;
using Veloce.GameDetection;
using Veloce.Optimization;

namespace Veloce.App.Cli
{
    public static class HeadlessCliRunner
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        public static bool IsHeadlessCommand(string[]? args)
        {
            if (args == null || args.Length == 0) return false;
            return args.Any(a =>
                a.Equals("--restore-all", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--status", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--export-preset", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--import-preset", StringComparison.OrdinalIgnoreCase));
        }

        public static async Task<int> ExecuteAsync(
            string[] args,
            TextWriter output,
            SnapshotEngine? snapshotEngine = null,
            BoostEngine? boostEngine = null,
            GameProfileRepository? gameRepo = null)
        {
            if (args == null || args.Length == 0)
            {
                WriteJson(output, new { ok = false, error = "Missing CLI arguments." });
                return 2;
            }

            string command = args[0].Trim();
            snapshotEngine ??= new SnapshotEngine();
            boostEngine ??= new BoostEngine(snapshotEngine);
            gameRepo ??= new GameProfileRepository();

            try
            {
                if (command.Equals("--status", StringComparison.OrdinalIgnoreCase))
                {
                    if (args.Length != 1)
                    {
                        WriteJson(output, new { ok = false, error = "--status takes no additional arguments." });
                        return 2;
                    }

                    var snapshots = snapshotEngine.GetAllSnapshots();
                    var active = snapshots.Where(s => s.CanRetry).ToArray();
                    WriteJson(output, new
                    {
                        ok = true,
                        command = "status",
                        version = "2.0.0",
                        windows = WindowsVersionInfo.ReleaseLabel,
                        build = WindowsVersionInfo.BuildNumber,
                        isArm64 = WindowsVersionInfo.IsArm64,
                        isElevated = PowerBrokerClient.IsElevated(),
                        brokerAvailable = PowerBrokerClient.IsBrokerAvailable(),
                        totalSnapshots = snapshots.Count,
                        restorableSnapshots = active.Length,
                        recoveryRequired = snapshots.Any(s => s.RecoveryRequired),
                        snapshots = active.Select(s => new
                        {
                            id = s.Id,
                            game = s.GameName,
                            createdAtUtc = s.CreatedAt,
                            pendingItems = s.Items.Count(i => i.NeedsRestore),
                            conflicts = s.Items.Count(i => i.HasRestoreConflict)
                        }).ToArray()
                    });
                    return 0;
                }

                if (command.Equals("--restore-all", StringComparison.OrdinalIgnoreCase))
                {
                    if (args.Length != 1)
                    {
                        WriteJson(output, new { ok = false, error = "--restore-all takes no additional arguments." });
                        return 2;
                    }

                    var candidates = snapshotEngine.GetAllSnapshots().Where(s => s.CanRetry).OrderByDescending(s => s.CreatedAt).ToArray();
                    var restoredIds = new List<string>();
                    var failedIds = new List<string>();

                    foreach (var snap in candidates)
                    {
                        var result = snap.IsActive || snap.RecoveryRequired
                            ? await boostEngine.RestoreWithResultAsync(snap).ConfigureAwait(false)
                            : new SnapshotRestoreResult(true, snapshotEngine.SaveSnapshot(snap));

                        if (result.SettingsRestored && result.Saved)
                            restoredIds.Add(snap.Id);
                        else
                            failedIds.Add(snap.Id);
                    }

                    bool ok = failedIds.Count == 0;
                    WriteJson(output, new
                    {
                        ok,
                        command = "restore-all",
                        processed = candidates.Length,
                        restored = restoredIds,
                        failed = failedIds
                    });
                    return ok ? 0 : 1;
                }

                if (command.Equals("--export-preset", StringComparison.OrdinalIgnoreCase))
                {
                    if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
                    {
                        WriteJson(output, new { ok = false, error = "--export-preset requires a destination file path." });
                        return 2;
                    }

                    string path = args[1];
                    var config = ConfigurationManager.Current;
                    var games = gameRepo.GetAllProfiles();
                    PresetService.ExportPreset(path, config, games);

                    WriteJson(output, new
                    {
                        ok = true,
                        command = "export-preset",
                        path = Path.GetFullPath(path),
                        gameTemplatesCount = games.Count
                    });
                    return 0;
                }

                if (command.Equals("--import-preset", StringComparison.OrdinalIgnoreCase))
                {
                    if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
                    {
                        WriteJson(output, new { ok = false, error = "--import-preset requires a source file path." });
                        return 2;
                    }

                    string path = args[1];
                    var config = ConfigurationManager.Current;
                    var games = gameRepo.GetAllProfiles();
                    var preview = PresetService.PreviewImport(path, config, games);
                    var updatedGames = PresetService.ApplyImport(preview, config, games, g => gameRepo.AddOrUpdateProfile(g));

                    WriteJson(output, new
                    {
                        ok = true,
                        command = "import-preset",
                        path = Path.GetFullPath(path),
                        changesApplied = preview.Changes.Count,
                        matchedGamesUpdated = updatedGames.Count
                    });
                    return 0;
                }

                WriteJson(output, new { ok = false, error = $"Unknown headless CLI command '{command}'." });
                return 2;
            }
            catch (Exception ex)
            {
                WriteJson(output, new { ok = false, command, error = ex.Message });
                return 1;
            }
        }

        private static void WriteJson(TextWriter output, object payload)
        {
            output.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
            output.Flush();
        }
    }
}
