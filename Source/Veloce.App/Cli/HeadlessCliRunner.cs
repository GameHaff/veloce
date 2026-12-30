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

namespace Veloce.App.Cli;

public static class HeadlessCliRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly string[] SupportedCommands = ["--restore-all", "--status", "--export-preset", "--import-preset"];
    private static readonly HashSet<string> AppSwitchArgs = new(StringComparer.OrdinalIgnoreCase)
        { "--console", "-c", "--safe-mode", "/safe", "-safe", "-tray", "--minimized", "/minimized", "-silent" };

    public static bool IsHeadlessCommand(string[]? args) =>
        args is { Length: > 0 } && args.Any(a => SupportedCommands.Any(c => c.Equals(a, StringComparison.OrdinalIgnoreCase)));

    public static async Task<int> ExecuteAsync(string[] args, TextWriter output, SnapshotEngine? snapshotEngine = null, BoostEngine? boostEngine = null, GameProfileRepository? gameRepo = null)
    {
        var cliArgs = (args ?? Array.Empty<string>()).Where(a => !AppSwitchArgs.Contains(a.Trim())).ToArray();
        if (cliArgs.Length == 0) return Fail(output, "Missing CLI arguments.");
        string command = cliArgs[0].Trim();
        snapshotEngine ??= new SnapshotEngine();
        boostEngine ??= new BoostEngine(snapshotEngine);
        gameRepo ??= new GameProfileRepository();

        try
        {
            if (command.Equals("--status", StringComparison.OrdinalIgnoreCase))
            {
                if (cliArgs.Length != 1) return Fail(output, "--status takes no additional arguments.");
                var snapshots = snapshotEngine.GetAllSnapshots();
                var active = snapshots.Where(s => s.CanRetry).ToArray();
                bool unreadable = snapshotEngine.HasUnreadableSnapshots;
                return Ok(output, new
                {
                    ok = true, command = "status", version = "2.0.0-alpha.3",
                    windows = WindowsVersionInfo.ReleaseLabel, build = WindowsVersionInfo.BuildNumber, isArm64 = WindowsVersionInfo.IsArm64,
                    isElevated = PowerBrokerClient.IsElevated(), brokerAvailable = PowerBrokerClient.IsBrokerAvailable(),
                    totalSnapshots = snapshots.Count, restorableSnapshots = active.Length,
                    hasUnreadableSnapshots = unreadable,
                    recoveryRequired = snapshots.Any(s => s.RecoveryRequired) || unreadable,
                    snapshots = active.Select(s => new { id = s.Id, game = s.GameName, createdAtUtc = s.CreatedAt, pendingItems = s.Items.Count(i => i.NeedsRestore), conflicts = s.Items.Count(i => i.HasRestoreConflict) }).ToArray()
                });
            }

            if (command.Equals("--restore-all", StringComparison.OrdinalIgnoreCase))
            {
                if (cliArgs.Length != 1) return Fail(output, "--restore-all takes no additional arguments.");
                var candidates = snapshotEngine.GetAllSnapshots().Where(s => s.CanRetry).OrderByDescending(s => s.CreatedAt).ToArray();
                bool unreadable = snapshotEngine.HasUnreadableSnapshots;
                List<string> restoredIds = [], failedIds = [];
                foreach (var snap in candidates)
                {
                    var res = snap.IsActive || snap.RecoveryRequired
                        ? await boostEngine.RestoreWithResultAsync(snap).ConfigureAwait(false)
                        : new SnapshotRestoreResult(true, snapshotEngine.SaveSnapshot(snap));
                    (res.SettingsRestored && res.Saved ? restoredIds : failedIds).Add(snap.Id);
                }
                bool ok = failedIds.Count == 0 && !unreadable;
                WriteJson(output, new { ok, command = "restore-all", processed = candidates.Length, restored = restoredIds, failed = failedIds, hasUnreadableSnapshots = unreadable });
                return ok ? 0 : 1;
            }

            if (command.Equals("--export-preset", StringComparison.OrdinalIgnoreCase))
            {
                if (cliArgs.Length != 2 || string.IsNullOrWhiteSpace(cliArgs[1])) return Fail(output, "--export-preset requires a destination file path.");
                var games = gameRepo.GetAllProfiles();
                PresetService.ExportPreset(cliArgs[1], ConfigurationManager.Current, games);
                return Ok(output, new { ok = true, command = "export-preset", path = Path.GetFullPath(cliArgs[1]), gameTemplatesCount = games.Count });
            }

            if (command.Equals("--import-preset", StringComparison.OrdinalIgnoreCase))
            {
                if (cliArgs.Length != 2 || string.IsNullOrWhiteSpace(cliArgs[1])) return Fail(output, "--import-preset requires a source file path.");
                var config = ConfigurationManager.Current;
                var games = gameRepo.GetAllProfiles();
                var preview = PresetService.PreviewImport(cliArgs[1], config, games);
                var updated = PresetService.ApplyImport(preview, config, games, gameRepo.AddOrUpdateProfile);
                return Ok(output, new { ok = true, command = "import-preset", path = Path.GetFullPath(cliArgs[1]), changesApplied = preview.Changes.Count, matchedGamesUpdated = updated.Count });
            }

            return Fail(output, $"Unknown headless CLI command '{command}'.");
        }
        catch (Exception ex) { WriteJson(output, new { ok = false, command, error = ex.Message }); return 1; }
    }

    private static int Ok(TextWriter output, object payload) { WriteJson(output, payload); return 0; }
    private static int Fail(TextWriter output, string error) { WriteJson(output, new { ok = false, error }); return 2; }
    private static void WriteJson(TextWriter output, object payload) { output.WriteLine(JsonSerializer.Serialize(payload, JsonOptions)); output.Flush(); }
}
