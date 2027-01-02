using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public class HoYoPlayScanner : IGameScanner
{
    public string LauncherName => "HoYoPlay";
    private readonly IReadOnlyList<string>? _customRoots;

    private static readonly (string Name, string[] RelativeCandidates)[] KnownTitles =
    [
        ("Honkai: Star Rail",
        [
            "StarRail.exe",
            @"Games\StarRail.exe",
            @"Game\StarRail.exe",
            @"Star Rail\Games\StarRail.exe",
            @"Star Rail\Game\StarRail.exe",
            @"Star Rail Game\StarRail.exe",
            @"games\Star Rail Game\StarRail.exe"
        ]),
        ("Genshin Impact",
        [
            "GenshinImpact.exe",
            "YuanShen.exe",
            @"Genshin Impact game\GenshinImpact.exe",
            @"Genshin Impact\Genshin Impact game\GenshinImpact.exe",
            @"games\Genshin Impact game\GenshinImpact.exe"
        ]),
        ("Zenless Zone Zero",
        [
            "ZenlessZoneZero.exe",
            @"ZenlessZoneZero Game\ZenlessZoneZero.exe",
            @"games\ZenlessZoneZero Game\ZenlessZoneZero.exe"
        ]),
        ("Honkai Impact 3rd",
        [
            "BH3.exe",
            @"Games\BH3.exe",
            @"Honkai Impact 3rd\Games\BH3.exe",
            @"Honkai Impact 3rd glb\Games\BH3.exe",
            @"games\Honkai Impact 3rd glb\Games\BH3.exe"
        ])
    ];

    public HoYoPlayScanner() : this(null) { }
    internal HoYoPlayScanner(IEnumerable<string>? customRoots) => _customRoots = customRoots?.ToList();

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => ExecutableCandidate.RunScanAsync(LauncherName, ct, list =>
    {
        var roots = _customRoots ?? CollectDefaultRoots();
        list.AddRange(ScanRoots(roots, ct));
    });

    internal static List<GameProfile> ScanRoots(IEnumerable<string> roots, CancellationToken ct = default)
    {
        var results = new List<GameProfile>();
        var seenExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        var visitedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in roots)
        {
            if (ExecutableCandidate.TryNormalizePath(raw) is { } norm && visitedRoots.Add(norm))
                queue.Enqueue(norm);
        }

        while (queue.Count > 0 && !ct.IsCancellationRequested)
        {
            string root = queue.Dequeue();
            if (!Directory.Exists(root)) continue;

            // Check config.ini for game_install_path entries (HoYoPlay / legacy launchers)
            foreach (var extraPath in ReadGameInstallPathsFromConfig(root))
            {
                if (ExecutableCandidate.TryNormalizePath(extraPath) is { } normExtra && visitedRoots.Add(normExtra))
                    queue.Enqueue(normExtra);
            }

            foreach (var (name, candidates) in KnownTitles)
            {
                if (ct.IsCancellationRequested) break;
                foreach (var relative in candidates)
                {
                    string? resolved = ExecutableCandidate.TryResolveContainedPath(root, relative, requireExe: true);
                    if (resolved == null || !File.Exists(resolved)) continue;
                    if (ExecutableCandidate.IsNonGameLauncherOrUtility(name, resolved, null, Path.GetDirectoryName(resolved))) continue;
                    if (!seenExes.Add(resolved)) break;
                    string installDir = Path.GetDirectoryName(resolved) ?? root;
                    results.Add(ExecutableCandidate.CreateProfile(name, resolved, installDir, "HoYoPlay"));
                    break;
                }
            }
        }

        return results;
    }

    private static IEnumerable<string> ReadGameInstallPathsFromConfig(string root)
    {
        string configPath = Path.Combine(root, "config.ini");
        if (!File.Exists(configPath)) yield break;
        string[] lines;
        try { lines = File.ReadAllLines(configPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }

        foreach (var line in lines)
        {
            int idx = line.IndexOf('=');
            if (idx <= 0) continue;
            string key = line[..idx].Trim();
            if (!key.Equals("game_install_path", StringComparison.OrdinalIgnoreCase)) continue;
            string val = line[(idx + 1)..].Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(val)) yield return val;
        }
    }

    private static List<string> CollectDefaultRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows()) return [.. roots];

        try
        {
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                foreach (var subPath in new[] { @"Software\Cognosphere\HYP", @"Software\miHoYo\HYP" })
                {
                    using var hypKey = hive.OpenSubKey(subPath);
                    if (hypKey == null) continue;
                    CollectRegistryInstallPaths(hypKey, roots);
                    foreach (var childName in hypKey.GetSubKeyNames())
                    {
                        using var child = hypKey.OpenSubKey(childName);
                        if (child != null) CollectRegistryInstallPaths(child, roots);
                    }
                }

                foreach (var uninstallPath in new[]
                {
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                    @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
                })
                {
                    using var uninstallKey = hive.OpenSubKey(uninstallPath);
                    if (uninstallKey == null) continue;
                    foreach (var subName in uninstallKey.GetSubKeyNames())
                    {
                        using var entry = uninstallKey.OpenSubKey(subName);
                        if (entry == null) continue;
                        string publisher = entry.GetValue("Publisher") as string ?? string.Empty;
                        string displayName = entry.GetValue("DisplayName") as string ?? string.Empty;
                        bool matchesPublisher = publisher.Contains("Cognosphere", StringComparison.OrdinalIgnoreCase)
                            || publisher.Contains("HoYoverse", StringComparison.OrdinalIgnoreCase)
                            || publisher.Contains("miHoYo", StringComparison.OrdinalIgnoreCase)
                            || displayName.Contains("Star Rail", StringComparison.OrdinalIgnoreCase)
                            || displayName.Contains("Genshin Impact", StringComparison.OrdinalIgnoreCase)
                            || displayName.Contains("Zenless Zone Zero", StringComparison.OrdinalIgnoreCase)
                            || displayName.Contains("Honkai Impact", StringComparison.OrdinalIgnoreCase)
                            || displayName.Contains("HoYoPlay", StringComparison.OrdinalIgnoreCase);
                        if (matchesPublisher && entry.GetValue("InstallLocation") is string loc && !string.IsNullOrWhiteSpace(loc))
                            roots.Add(loc);
                    }
                }
            }
        }
        catch (Exception ex) { Logger.Warning($"Failed to query HoYoPlay registry paths: {ex.Message}", "GameDiscovery"); }

        try
        {
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                string root = drive.RootDirectory.FullName;
                foreach (var rel in new[]
                {
                    @"Program Files\HoYoPlay",
                    @"Program Files\HoYoPlay\games",
                    @"Program Files\Star Rail",
                    @"Program Files\Genshin Impact",
                    @"Program Files\ZenlessZoneZero",
                    @"Program Files\Honkai Impact 3rd",
                    "HoYoPlay",
                    @"HoYoPlay\games"
                })
                {
                    string candidate = Path.Combine(root, rel);
                    if (Directory.Exists(candidate)) roots.Add(candidate);
                }
            }
        }
        catch (Exception ex) { Logger.Warning($"Failed to enumerate drives for HoYoPlay discovery: {ex.Message}", "GameDiscovery"); }

        return [.. roots];
    }

    private static void CollectRegistryInstallPaths(RegistryKey key, HashSet<string> roots)
    {
        foreach (var valueName in new[] { "InstallPath", "InstallLocation", "GameInstallPath" })
        {
            if (key.GetValue(valueName) is string p && !string.IsNullOrWhiteSpace(p))
                roots.Add(p);
        }
    }
}
