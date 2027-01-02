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
        "launcher", "anticheat", "anti-cheat", "nexonplug", "webhelper", "cefprocess", "overlay", "bootstrapper"
    ];

    private static readonly string[] ExactAuxNames = ["updater", "ngm", "ngm64"];

    // Directory scans cannot determine game identity from file size alone; filter well-known helpers.
    internal static bool IsAuxiliary(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        return AuxTerms.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase)) ||
               ExactAuxNames.Any(exact => name.Equals(exact, StringComparison.OrdinalIgnoreCase));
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
            if (exe != null && File.Exists(exe))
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
                    if (FindLargestTopLevelExe(normSub) is { } mainExe)
                        target.Add(CreateProfile(Path.GetFileName(normSub), mainExe, normSub, launcher));
                }
                catch { }
            }
        }
    }
}
