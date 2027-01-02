using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;

namespace Veloce.GameDetection.Discovery;

internal static class ExecutableCandidate
{
    private static readonly string[] AuxTerms =
    [
        "crashhandler", "crashreport", "crashpad", "crashdump", "unins", "redist", "setup", "install",
        "launcher", "anticheat", "anti-cheat", "nexonplug", "nexonplay", "webhelper", "cefprocess", "overlay",
        "bootstrapper", "hyphelper", "krlauncher", "kurolauncher", "nikke_launcher", "zfgamebrowser",
        "leagueclient", "riotclient", "ubisoftconnect", "minecraftlauncher"
    ];

    private static readonly string[] ExactAuxNames = ["updater", "ngm", "ngm64", "hyp", "hoyoplay", "battle.net", "epicgameslauncher", "eadesktop"];

    private static readonly HashSet<string> ExcludedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "nexonplug", "nexonplay", "nexonlauncher", "ngm", "ngm64",
        "hyp", "hoyoplay", "hyphelper",
        "krlauncher", "kurolauncher", "kurogameslauncher",
        "riotclientservices", "riotclientux", "leagueclient", "leagueclientux", "leagueclientuxrender",
        "battle.net", "battlenet", "epicgameslauncher", "eadesktop", "ubisoftconnect", "upc",
        "nikke_launcher", "zfgamebrowser", "minecraftlauncher",
        "losslessscaling", "wallpaper32", "wallpaper64", "borderlessgaming", "3dmark",
        "crosshairx", "controllercompanion", "soundpad", "obs64", "obs32",
        "fpsmonitor", "vtube studio", "blender", "aseprite",
        "vrserver", "vrmonitor", "ovrtoolkit", "virtualdesktop.streamer"
    };

    private static readonly HashSet<string> ExcludedDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "lossless scaling", "wallpaper engine", "borderless gaming", "3dmark",
        "crosshair x", "controller companion", "soundpad", "obs studio",
        "fps monitor", "vtube studio", "blender", "aseprite",
        "steamvr", "ovr toolkit", "virtual desktop", "minecraft launcher",
        "nexonplug", "nexon play", "nexon launcher", "hoyoplay", "kuro launcher",
        "riot client", "league client", "battle.net", "epic games launcher", "ea app",
        "ubisoft connect", "steamworks shared", "steamworks common redistributables"
    };

    private static readonly string[] ExcludedNamePrefixes = ["proton", "steam linux runtime", "steamworks"];

    // Directory scans cannot determine game identity from file size alone; filter well-known helpers.
    internal static bool IsAuxiliary(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        return AuxTerms.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase)) ||
               ExactAuxNames.Any(exact => name.Equals(exact, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsNonGameLauncherOrUtility(string? displayName, string? executablePath, string? processName = null, string? installDir = null)
    {
        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            if (IsAuxiliary(executablePath)) return true;
            string exeName = Path.GetFileNameWithoutExtension(executablePath);
            if (!string.IsNullOrWhiteSpace(exeName) && ExcludedProcessNames.Contains(exeName)) return true;
        }

        if (!string.IsNullOrWhiteSpace(processName))
        {
            string cleanProc = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName[..^4] : processName;
            if (ExcludedProcessNames.Contains(cleanProc.Trim())) return true;
        }

        if (MatchesExcludedDisplayOrFolderName(displayName)) return true;
        if (!string.IsNullOrWhiteSpace(installDir))
        {
            string folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(installDir));
            if (MatchesExcludedDisplayOrFolderName(folderName)) return true;
        }

        return false;
    }

    private static bool MatchesExcludedDisplayOrFolderName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        string trimmed = value.Trim();
        return ExcludedDisplayNames.Contains(trimmed) ||
               ExcludedNamePrefixes.Any(prefix => trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    internal static string? TryNormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim().Trim('"').Trim())); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return null; }
    }

    internal static string? TryResolveContainedPath(string? baseDirectory, string? childPath, bool requireExe = false)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory) || string.IsNullOrWhiteSpace(childPath)) return null;
        string trimmedChild = childPath.Trim().Trim('"').Trim();
        if (Path.IsPathRooted(trimmedChild)) return null;

        string? normalizedBase = TryNormalizePath(baseDirectory);
        if (normalizedBase == null || !Path.IsPathFullyQualified(normalizedBase)) return null;
        try
        {
            string resolved = Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmedChild, normalizedBase));
            string relative = Path.GetRelativePath(normalizedBase, resolved);
            if (relative is "." or ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
                return null;
            if ((File.Exists(resolved) || Directory.Exists(resolved)) && PowerBrokerProtocol.HasReparsePointInPath(resolved))
                return null;
            return !requireExe || Path.GetExtension(resolved).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? resolved : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return null; }
    }

    internal static long SafeFileLength(string path)
    {
        try { var info = new FileInfo(path); return info.Exists ? info.Length : 0; }
        catch { return 0; }
    }

    internal static GameProfile CreateProfile(string name, string executablePath, string installDirectory, string launcher) => new()
    {
        Name = name, ExecutablePath = executablePath, ProcessName = Path.GetFileNameWithoutExtension(executablePath),
        Launcher = launcher, DiscoverySource = "AutoDiscovered", InstallationDirectory = installDirectory,
        AutoRestore = true, ProfileType = PerformanceProfileType.Gaming
    };

    internal static string? FindLargestTopLevelExe(string folder) =>
        Directory.GetFiles(folder, "*.exe", SearchOption.TopDirectoryOnly)
            .Select(TryNormalizePath)
            .Where(e => e != null && !IsAuxiliary(e) && TryResolveContainedPath(folder, Path.GetFileName(e), requireExe: true) != null)
            .Select(e => e!)
            .OrderByDescending(SafeFileLength)
            .FirstOrDefault();

    internal static Task<List<GameProfile>> RunScanAsync(string launcher, CancellationToken ct, Action<List<GameProfile>> scan) => Task.Run(() =>
    {
        var list = new List<GameProfile>();
        try { scan(list); }
        catch (Exception ex) { Logger.Error($"{launcher} scan error: {ex.Message}", "GameDiscovery"); }
        return list;
    }, ct);

    internal static void AddKnownExecutables(List<GameProfile> target, string launcher, IEnumerable<(string Name, string Exe)> candidates, bool normalize, CancellationToken ct)
    {
        foreach (var (name, rawExe) in candidates)
        {
            if (ct.IsCancellationRequested) break;
            string? exe = normalize ? TryNormalizePath(rawExe) : rawExe;
            if (exe != null && File.Exists(exe) && !IsNonGameLauncherOrUtility(name, exe))
                target.Add(CreateProfile(name, exe, Path.GetDirectoryName(exe) ?? string.Empty, launcher));
        }
    }

    internal static void ScanDirectoryRoots(List<GameProfile> target, string launcher, IEnumerable<string> roots, CancellationToken ct)
    {
        foreach (var root in roots)
        {
            if (ct.IsCancellationRequested) break;
            string? normRoot = TryNormalizePath(root);
            if (normRoot == null || !Directory.Exists(normRoot)) continue;
            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(normRoot); } catch { continue; }
            foreach (var sub in subDirs)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    if (TryNormalizePath(sub) is not { } normSub) continue;
                    if (target.Any(g => g.InstallationDirectory.Equals(normSub, StringComparison.OrdinalIgnoreCase))) continue;
                    string folderName = Path.GetFileName(normSub);
                    if (FindLargestTopLevelExe(normSub) is { } mainExe && !IsNonGameLauncherOrUtility(folderName, mainExe, null, normSub))
                        target.Add(CreateProfile(folderName, mainExe, normSub, launcher));
                }
                catch { }
            }
        }
    }
}
