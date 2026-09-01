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
                                var (gameName, installDir) = ParseManifest(manifest);
                                if (string.IsNullOrEmpty(gameName) || string.IsNullOrEmpty(installDir)) continue;

                                string gameFolder = Path.Combine(commonDir, installDir);
                                if (!Directory.Exists(gameFolder)) continue;

                                string? primaryExe = FindPrimaryExecutable(gameFolder);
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
                                        AutoBoost = true,
                                        AutoRestore = true,
                                        Priority = ProcessPriorityLevel.High,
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
                if (key?.GetValue("SteamPath") is string path) return path;

                using var key64 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
                if (key64?.GetValue("InstallPath") is string p64) return p64;
            }
            catch { }

            string def = @"C:\Program Files (x86)\Steam";
            return Directory.Exists(def) ? def : null;
        }

        private static List<string> GetSteamLibraries(string steamPath)
        {
            var libs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamPath };
            string vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                try
                {
                    string content = File.ReadAllText(vdfPath);
                    var matches = Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\"");
                    foreach (Match m in matches)
                    {
                        if (m.Groups.Count > 1)
                        {
                            string p = m.Groups[1].Value.Replace(@"\\", @"\");
                            if (Directory.Exists(p)) libs.Add(p);
                        }
                    }
                }
                catch { }
            }
            return libs.ToList();
        }

        private static (string Name, string InstallDir) ParseManifest(string acfPath)
        {
            string content = File.ReadAllText(acfPath);
            var mName = Regex.Match(content, "\"name\"\\s+\"([^\"]+)\"");
            var mDir = Regex.Match(content, "\"installdir\"\\s+\"([^\"]+)\"");
            return (mName.Success ? mName.Groups[1].Value : "", mDir.Success ? mDir.Groups[1].Value : "");
        }

        private static string? FindPrimaryExecutable(string folder)
        {
            try
            {
                var exes = Directory.GetFiles(folder, "*.exe", SearchOption.TopDirectoryOnly)
                    .Where(e => !IsExcludedExe(e))
                    .OrderByDescending(e => new FileInfo(e).Length)
                    .ToList();

                if (exes.Count > 0) return exes[0];

                // Search up to 2 levels of subdirectories (e.g. Binaries/Win64, bin/x64) without full disk crawl
                var subExes = new List<string>();
                foreach (var sub in Directory.GetDirectories(folder))
                {
                    try
                    {
                        var found = Directory.GetFiles(sub, "*.exe", SearchOption.TopDirectoryOnly)
                            .Where(e => !IsExcludedExe(e));
                        subExes.AddRange(found);

                        foreach (var sub2 in Directory.GetDirectories(sub))
                        {
                            try
                            {
                                var found2 = Directory.GetFiles(sub2, "*.exe", SearchOption.TopDirectoryOnly)
                                    .Where(e => !IsExcludedExe(e));
                                subExes.AddRange(found2);
                            }
                            catch { }
                        }
                    }
                    catch { }
                }

                return subExes.OrderByDescending(e => new FileInfo(e).Length).FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }

        private static bool IsExcludedExe(string path)
        {
            string name = Path.GetFileName(path).ToLowerInvariant();
            return name.Contains("crash") || name.Contains("unitycrash") || name.Contains("unins") ||
                   name.Contains("redist") || name.Contains("setup") || name.Contains("dxwebsetup") ||
                   name.Contains("vcredist") || name.Contains("install");
        }
    }
}
