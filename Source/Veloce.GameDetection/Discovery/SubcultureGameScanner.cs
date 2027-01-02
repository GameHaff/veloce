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

public class SubcultureGameScanner : IGameScanner
{
    public string LauncherName => "PC Client";
    private readonly IReadOnlyList<string>? _customRoots;

    private static readonly (string Name, string[] RelativeCandidates)[] KnownTitles =
    [
        ("Wuthering Waves",
        [
            @"Client\Binaries\Win64\Client-Win64-Shipping.exe",
            @"Wuthering Waves Game\Client\Binaries\Win64\Client-Win64-Shipping.exe",
            @"Wuthering Waves\Wuthering Waves Game\Client\Binaries\Win64\Client-Win64-Shipping.exe"
        ]),
        ("GODDESS OF VICTORY: NIKKE",
        [
            "nikke.exe",
            @"game\nikke.exe",
            @"NIKKE\game\nikke.exe"
        ]),
        ("Girls' Frontline 2: Exilium",
        [
            "GF2_Exilium.exe",
            @"Game\GF2_Exilium.exe",
            @"GF2Exilium\Game\GF2_Exilium.exe"
        ]),
        ("Arknights: Endfield",
        [
            "Endfield.exe",
            "ArknightsEndfield.exe",
            @"Game\Endfield.exe",
            @"Endfield Game\Endfield.exe"
        ])
    ];

    private static readonly string[] KnownPublishers =
    [
        "Kuro Games", "Level Infinite", "HaoPlay", "Sunborn", "Yostar", "Gryphline"
    ];

    public SubcultureGameScanner() : this(null) { }
    internal SubcultureGameScanner(IEnumerable<string>? customRoots) => _customRoots = customRoots?.ToList();

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => ExecutableCandidate.RunScanAsync(LauncherName, ct, list =>
    {
        var roots = _customRoots ?? CollectDefaultRoots();
        list.AddRange(ScanRoots(roots, ct));
    });

    internal static List<GameProfile> ScanRoots(IEnumerable<string> roots, CancellationToken ct = default)
    {
        var results = new List<GameProfile>();
        var seenExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visitedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in roots)
        {
            if (ct.IsCancellationRequested) break;
            if (ExecutableCandidate.TryNormalizePath(raw) is not { } root || !visitedRoots.Add(root)) continue;
            if (!Directory.Exists(root)) continue;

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
                    results.Add(ExecutableCandidate.CreateProfile(name, resolved, installDir, "PC Client"));
                    break;
                }
            }
        }

        return results;
    }

    private static List<string> CollectDefaultRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows()) return [.. roots];

        try
        {
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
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
                        if (!KnownPublishers.Any(p => publisher.Contains(p, StringComparison.OrdinalIgnoreCase))) continue;
                        if (entry.GetValue("InstallLocation") is string loc && !string.IsNullOrWhiteSpace(loc))
                            roots.Add(loc);
                    }
                }
            }
        }
        catch (Exception ex) { Logger.Warning($"Failed to query subculture game registry paths: {ex.Message}", "GameDiscovery"); }

        try
        {
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                string root = drive.RootDirectory.FullName;
                foreach (var rel in new[]
                {
                    "Wuthering Waves", "NIKKE", "GF2Exilium", "Arknights Endfield",
                    @"Program Files\Wuthering Waves", @"Program Files\NIKKE"
                })
                {
                    string candidate = Path.Combine(root, rel);
                    if (Directory.Exists(candidate)) roots.Add(candidate);
                }
            }
        }
        catch (Exception ex) { Logger.Warning($"Failed to enumerate drives for subculture game discovery: {ex.Message}", "GameDiscovery"); }

        return [.. roots];
    }
}
