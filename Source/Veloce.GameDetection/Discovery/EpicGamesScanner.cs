using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public class EpicGamesScanner : IGameScanner
{
    public string LauncherName => "Epic";

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => ExecutableCandidate.RunScanAsync(LauncherName, ct, list =>
    {
        string manifestsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        if (!Directory.Exists(manifestsDir)) return;
        foreach (var file in Directory.GetFiles(manifestsDir, "*.item"))
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var r = doc.RootElement;
                string Str(string p) => r.TryGetProperty(p, out var prop) ? prop.GetString() ?? "" : "";
                if (CreateProfile(Str("DisplayName"), Str("InstallLocation"), Str("LaunchExecutable")) is { } profile) list.Add(profile);
            }
            catch { }
        }
    });

    internal static GameProfile? CreateProfile(string name, string installLocation, string launchExecutable)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string? normalizedDir = ExecutableCandidate.TryNormalizePath(installLocation);
        string? fullExe = ExecutableCandidate.TryResolveContainedPath(normalizedDir, launchExecutable, requireExe: true);
        return normalizedDir != null && fullExe != null && File.Exists(fullExe)
            ? ExecutableCandidate.CreateProfile(name.Trim(), fullExe, normalizedDir, "Epic") : null;
    }
}
