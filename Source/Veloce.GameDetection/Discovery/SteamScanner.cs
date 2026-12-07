using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery
{
    public class SteamScanner : IGameScanner
    {
        public string LauncherName => "Steam";

        public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var list = new List<GameProfile>();
                try
                {
                    string? steamPath = GetSteamInstallPath();
                    if (string.IsNullOrEmpty(steamPath) || !Directory.Exists(steamPath))
                    {
                        return list;
                    }

                    var libraryFolders = GetSteamLibraries(steamPath);
                    foreach (var lib in libraryFolders)
                    {
                        if (ct.IsCancellationRequested) break;
                        string steamApps = Path.Combine(lib, "steamapps");
                        if (!Directory.Exists(steamApps)) continue;

                        string commonDir = Path.Combine(steamApps, "common");
                        var manifests = Directory.GetFiles(steamApps, "appmanifest_*.acf");

                        foreach (var manifest in manifests)
                        {
                            if (ct.IsCancellationRequested) break;
                            try
                            {
                                var (gameName, installDir, isInstalled) = ParseManifest(File.ReadAllText(manifest));
                                if (!isInstalled || string.IsNullOrWhiteSpace(gameName) || string.IsNullOrWhiteSpace(installDir)) continue;

                                string? gameFolder = ExecutableCandidate.TryResolveContainedPath(commonDir, installDir, requireExe: false);
                                if (gameFolder == null || !Directory.Exists(gameFolder)) continue;

                                string? primaryExe = ExecutableCandidate.TryNormalizePath(FindPrimaryExecutable(gameFolder));
                                if (!string.IsNullOrEmpty(primaryExe) && File.Exists(primaryExe))
                                {
                                    string procName = Path.GetFileNameWithoutExtension(primaryExe);
                                    list.Add(new GameProfile
                                    {
                                        Name = gameName,
                                        ExecutablePath = primaryExe,
                                        ProcessName = procName,
                                        Launcher = "Steam",
                                        DiscoverySource = "AutoDiscovered",
                                        InstallationDirectory = gameFolder,
                                        AutoRestore = true,
                                        ProfileType = PerformanceProfileType.Gaming
                                    });
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error($"Steam scan error: {ex.Message}", "GameDiscovery");
                }
                return list;
            }, ct);
        }

        private static string? GetSteamInstallPath()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                if (key?.GetValue("SteamPath") is string path &&
                    ExecutableCandidate.TryNormalizePath(path) is { } normalizedHkcu)
                {
                    return normalizedHkcu;
                }

                using var key64 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
                if (key64?.GetValue("InstallPath") is string p64 &&
                    ExecutableCandidate.TryNormalizePath(p64) is { } normalizedHklm)
                {
                    return normalizedHklm;
                }
            }
            catch { }

            string def = @"C:\Program Files (x86)\Steam";
            return Directory.Exists(def) ? ExecutableCandidate.TryNormalizePath(def) : null;
        }

        internal static List<string> ParseLibraryPathsFromVdf(string steamPath, string vdfContent)
        {
            var libs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (ExecutableCandidate.TryNormalizePath(steamPath) is { } rootLib)
                libs.Add(rootLib);

            var matches = Regex.Matches(vdfContent, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
            foreach (Match m in matches)
            {
                if (m.Groups.Count <= 1) continue;
                string raw = UnescapeVdfString(m.Groups[1].Value);
                if (ExecutableCandidate.TryNormalizePath(raw) is { } normalized)
                    libs.Add(normalized);
            }
            return libs.ToList();
        }

        private static string UnescapeVdfString(string value)
        {
            if (value.StartsWith(@"\\\\", StringComparison.Ordinal))
                return @"\\" + value[4..].Replace(@"\\", @"\", StringComparison.Ordinal);
            if (value.StartsWith(@"\\", StringComparison.Ordinal))
                return @"\\" + value[2..].Replace(@"\\", @"\", StringComparison.Ordinal);
            return value.Replace(@"\\", @"\", StringComparison.Ordinal);
        }

        private static List<string> GetSteamLibraries(string steamPath)
        {
            string normalizedSteam = ExecutableCandidate.TryNormalizePath(steamPath) ?? steamPath;
            string vdfPath = Path.Combine(normalizedSteam, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath))
                return new List<string> { normalizedSteam };

            try
            {
                string content = File.ReadAllText(vdfPath);
                return ParseLibraryPathsFromVdf(normalizedSteam, content)
                    .Where(Directory.Exists)
                    .ToList();
            }
            catch
            {
                return new List<string> { normalizedSteam };
            }
        }

        internal static (string Name, string InstallDir, bool IsInstalled) ParseManifest(string content)
        {
            var mName = Regex.Match(content, "\"name\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
            var mDir = Regex.Match(content, "\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
            var mFlags = Regex.Match(content, "\"StateFlags\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase);
            bool isInstalled = !mFlags.Success || (int.TryParse(mFlags.Groups[1].Value, out int flags) && (flags & 4) != 0);
            return (mName.Success ? mName.Groups[1].Value : "", mDir.Success ? mDir.Groups[1].Value : "", isInstalled);
        }

        internal static string? FindPrimaryExecutable(string folder)
        {
            try
            {
                var exes = Directory.GetFiles(folder, "*.exe", SearchOption.TopDirectoryOnly)
                    .Where(e => !IsExcludedExe(e))
                    .OrderByDescending(SafeFileLength)
                    .ToList();

                if (exes.Count > 0) return exes[0];

                // Search up to 3 levels of subdirectories (e.g. Binaries/Win64, Game/Binaries/Win64) without full disk crawl
                var subExes = new List<string>();
                CollectSubdirectoryExes(folder, remainingDepth: 3, subExes);

                return subExes.OrderByDescending(SafeFileLength).FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }

        private static void CollectSubdirectoryExes(string directory, int remainingDepth, List<string> output)
        {
            if (remainingDepth <= 0) return;
            string[] children;
            try { children = Directory.GetDirectories(directory); }
            catch { return; }

            foreach (var sub in children)
            {
                try
                {
                    output.AddRange(Directory.GetFiles(sub, "*.exe", SearchOption.TopDirectoryOnly)
                        .Where(e => !IsExcludedExe(e)));
                    CollectSubdirectoryExes(sub, remainingDepth - 1, output);
                }
                catch { }
            }
        }

        private static long SafeFileLength(string path)
        {
            try { return new FileInfo(path).Length; }
            catch { return -1; }
        }

        private static bool IsExcludedExe(string path) => ExecutableCandidate.IsAuxiliary(path);
    }
}
