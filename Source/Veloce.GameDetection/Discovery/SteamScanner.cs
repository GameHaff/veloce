using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public class SteamScanner : IGameScanner
{
    public string LauncherName => "Steam";

    internal static readonly HashSet<string> ExcludedUtilityAppIds = new(StringComparer.Ordinal)
    {
        "228980", "993090", "431960", "388080", "223850", "1366800", "367670", "629520", "1905180",
        "966610", "1325860", "365670", "431730", "250820", "1068820", "382110", "1070560", "1391110",
        "1628350", "858210", "961940", "1054830", "1113280", "1245040", "1420170", "1493710",
        "1580130", "1887720", "2180100", "2348590", "2805730"
    };

    internal static bool IsExcludedApp(string appId, string name, string installDir, string? primaryExe = null) =>
        (!string.IsNullOrWhiteSpace(appId) && ExcludedUtilityAppIds.Contains(appId.Trim())) ||
        ExecutableCandidate.IsNonGameLauncherOrUtility(name, primaryExe, null, installDir);

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => ExecutableCandidate.RunScanAsync("Steam", ct, list =>
    {
        string? steamPath = GetSteamInstallPath();
        if (string.IsNullOrEmpty(steamPath) || !Directory.Exists(steamPath)) return;

        foreach (var lib in GetSteamLibraries(steamPath))
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                string steamApps = Path.Combine(lib, "steamapps"), commonDir = Path.Combine(steamApps, "common");
                if (!Directory.Exists(steamApps)) continue;

                foreach (var manifest in Directory.GetFiles(steamApps, "appmanifest_*.acf"))
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        string content = File.ReadAllText(manifest);
                        var (appId, name, installDir, isInstalled) = ParseManifestWithAppId(content);
                        if (!isInstalled || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(installDir)) continue;
                        if (IsExcludedApp(appId, name, installDir)) continue;
                        string? gameFolder = ExecutableCandidate.TryResolveContainedPath(commonDir, installDir, requireExe: false);
                        if (gameFolder == null || !Directory.Exists(gameFolder)) continue;
                        string? primaryExe = ExecutableCandidate.TryNormalizePath(FindPrimaryExecutable(gameFolder));
                        if (!string.IsNullOrEmpty(primaryExe) && File.Exists(primaryExe) && !IsExcludedApp(appId, name, installDir, primaryExe))
                            list.Add(ExecutableCandidate.CreateProfile(name, primaryExe, gameFolder, "Steam"));
                    }
                    catch (Exception ex) { Veloce.Core.Logging.Logger.Warning($"Failed to parse Steam manifest [{manifest}]: {ex.Message}", "GameDiscovery"); }
                }
            }
            catch (Exception ex) { Veloce.Core.Logging.Logger.Warning($"Failed to scan Steam library [{lib}]: {ex.Message}", "GameDiscovery"); }
        }
    });

    private static string? GetSteamInstallPath()
    {
        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (hkcu?.GetValue("SteamPath") is string p && ExecutableCandidate.TryNormalizePath(p) is { } norm && Directory.Exists(norm)) return norm;
            using var hklm = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            if (hklm?.GetValue("InstallPath") is string p64 && ExecutableCandidate.TryNormalizePath(p64) is { } norm64 && Directory.Exists(norm64)) return norm64;
        }
        catch (Exception ex) { Veloce.Core.Logging.Logger.Warning($"Failed to query Steam registry path: {ex.Message}", "GameDiscovery"); }
        const string def = @"C:\Program Files (x86)\Steam";
        return Directory.Exists(def) ? ExecutableCandidate.TryNormalizePath(def) : null;
    }

    internal static List<string> ParseLibraryPathsFromVdf(string steamPath, string vdfContent)
    {
        var libs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ExecutableCandidate.TryNormalizePath(steamPath) is { } rootLib) libs.Add(rootLib);
        foreach (Match m in Regex.Matches(vdfContent, "\"path\"\\s+\"((?:\\\\.|[^\"])+)\"", RegexOptions.IgnoreCase))
            if (m.Groups.Count > 1 && ExecutableCandidate.TryNormalizePath(UnescapeVdfString(m.Groups[1].Value)) is { } norm)
                libs.Add(norm);
        return libs.ToList();
    }

    private static string UnescapeVdfString(string v)
    {
        var sb = new System.Text.StringBuilder(v.Length);
        for (int i = 0; i < v.Length; i++)
        {
            if (v[i] == '\\' && i + 1 < v.Length)
            {
                char next = v[++i];
                sb.Append(next switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => next });
            }
            else sb.Append(v[i]);
        }
        return sb.ToString();
    }

    private static List<string> GetSteamLibraries(string steamPath)
    {
        string normalizedSteam = ExecutableCandidate.TryNormalizePath(steamPath) ?? steamPath;
        string vdfPath = Path.Combine(normalizedSteam, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdfPath)) return [normalizedSteam];
        try { return ParseLibraryPathsFromVdf(normalizedSteam, File.ReadAllText(vdfPath)).Where(Directory.Exists).ToList(); }
        catch (Exception ex) { Veloce.Core.Logging.Logger.Warning($"Failed to read Steam libraryfolders.vdf [{vdfPath}]: {ex.Message}", "GameDiscovery"); return [normalizedSteam]; }
    }

    internal static (string Name, string InstallDir, bool IsInstalled) ParseManifest(string content)
    {
        var (_, name, dir, installed) = ParseManifestWithAppId(content);
        return (name, dir, installed);
    }

    private static (string AppId, string Name, string InstallDir, bool IsInstalled) ParseManifestWithAppId(string content)
    {
        var mId = Regex.Match(content, "\"appid\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase);
        var mName = Regex.Match(content, "\"name\"\\s+\"((?:\\\\.|[^\"])+)\"", RegexOptions.IgnoreCase);
        var mDir = Regex.Match(content, "\"installdir\"\\s+\"((?:\\\\.|[^\"])+)\"", RegexOptions.IgnoreCase);
        var mFlags = Regex.Match(content, "\"StateFlags\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase);
        bool isInstalled = !mFlags.Success || (int.TryParse(mFlags.Groups[1].Value, out int flags) && (flags & 4) != 0);
        return (
            mId.Success ? mId.Groups[1].Value : "",
            mName.Success ? UnescapeVdfString(mName.Groups[1].Value) : "",
            mDir.Success ? UnescapeVdfString(mDir.Groups[1].Value) : "",
            isInstalled);
    }

    internal static string? FindPrimaryExecutable(string folder)
    {
        try
        {
            var top = Directory.GetFiles(folder, "*.exe", SearchOption.TopDirectoryOnly)
                .Where(e => !ExecutableCandidate.IsAuxiliary(e)).OrderByDescending(SafeFileLength).ToList();
            if (top.Count > 0) return top[0];
            var subExes = new List<string>();
            CollectSubdirectoryExes(folder, remainingDepth: 3, subExes);
            return subExes.OrderByDescending(SafeFileLength).FirstOrDefault();
        }
        catch { return null; }
    }

    private static void CollectSubdirectoryExes(string directory, int remainingDepth, List<string> output)
    {
        if (remainingDepth <= 0) return;
        string[] children;
        try { children = Directory.GetDirectories(directory); } catch { return; }
        foreach (var sub in children)
        {
            try
            {
                if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                output.AddRange(Directory.GetFiles(sub, "*.exe", SearchOption.TopDirectoryOnly).Where(e => !ExecutableCandidate.IsAuxiliary(e)));
                CollectSubdirectoryExes(sub, remainingDepth - 1, output);
            }
            catch { }
        }
    }

    private static long SafeFileLength(string path) { try { return new FileInfo(path).Length; } catch { return -1; } }
}
