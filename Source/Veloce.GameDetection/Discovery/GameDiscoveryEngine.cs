using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery
{
    public class DiscoveryProgress
    {
        public string CurrentLauncher { get; set; } = string.Empty;
        public int TotalDiscoveredSoFar { get; set; }
        public bool IsFinished { get; set; }
    }

    public class GameDiscoveryEngine
    {
        private readonly List<IGameScanner> _scanners;

        public GameDiscoveryEngine()
        {
            _scanners = new List<IGameScanner>
            {
                new SteamScanner(),
                new EpicGamesScanner(),
                new RiotGamesScanner(),
                new NexonScanner(),
                new BlizzardScanner(),
                new EAScanner(),
                new GogScanner(),
                new RobloxScanner(),
                new UbisoftScanner(),
                new XboxScanner()
            };
        }

        public async Task<List<GameProfile>> DiscoverAllGamesAsync(
            IProgress<DiscoveryProgress>? progress = null,
            CancellationToken ct = default)
        {
            var discoveredMap = new Dictionary<string, GameProfile>(StringComparer.OrdinalIgnoreCase);

            foreach (var scanner in _scanners)
            {
                if (ct.IsCancellationRequested) break;

                progress?.Report(new DiscoveryProgress
                {
                    CurrentLauncher = scanner.LauncherName,
                    TotalDiscoveredSoFar = discoveredMap.Count,
                    IsFinished = false
                });

                try
                {
                    var results = await scanner.ScanAsync(ct);
                    foreach (var game in results)
                    {
                        if (string.IsNullOrWhiteSpace(game.ExecutablePath)) continue;

                        string key = NormalizeGameKey(game.ExecutablePath, game.ProcessName);
                        if (!discoveredMap.ContainsKey(key))
                        {
                            discoveredMap[key] = game;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error($"Error scanning {scanner.LauncherName}: {ex.Message}", "GameDiscovery");
                }
            }

            var finalList = discoveredMap.Values.ToList();
            progress?.Report(new DiscoveryProgress
            {
                CurrentLauncher = "Complete",
                TotalDiscoveredSoFar = finalList.Count,
                IsFinished = true
            });

            return finalList;
        }

        public void MergeDiscoveredIntoRepository(
            List<GameProfile> discovered,
            GameProfileRepository repository)
        {
            var existing = repository.GetAllProfiles().ToList();
            var existingMap = new Dictionary<string, GameProfile>(StringComparer.OrdinalIgnoreCase);

            foreach (var p in existing)
            {
                string key = NormalizeGameKey(p.ExecutablePath, p.ProcessName);
                if (!string.IsNullOrEmpty(key) && !existingMap.ContainsKey(key))
                {
                    existingMap[key] = p;
                }
            }

            foreach (var game in discovered)
            {
                string key = NormalizeGameKey(game.ExecutablePath, game.ProcessName);
                existingMap.TryGetValue(key, out var existingProfile);
                if (existingProfile == null && game.Launcher == "Riot" && game.Name == "VALORANT")
                {
                    var gameDirectory = Path.GetDirectoryName(game.ExecutablePath);
                    if (gameDirectory != null)
                    {
                        var oldPath = Path.GetFullPath(Path.Combine(gameDirectory, "..", "..", "..", "VALORANT.exe"));
                        existingProfile = existing.FirstOrDefault(profile => !profile.IsCustom &&
                            profile.DiscoverySource == "AutoDiscovered" && profile.Launcher == "Riot" &&
                            profile.Name == "VALORANT" && string.Equals(profile.ExecutablePath, oldPath, StringComparison.OrdinalIgnoreCase));
                        if (existingProfile != null)
                        {
                            existingProfile.ExecutablePath = game.ExecutablePath;
                            existingProfile.ProcessName = game.ProcessName;
                            existingProfile.InstallationDirectory = game.InstallationDirectory;
                        }
                    }
                }
                if (existingProfile == null && game.Launcher == "Roblox")
                {
                    existingProfile = existing.FirstOrDefault(profile =>
                        profile.Launcher == "Roblox" && profile.DiscoverySource == "AutoDiscovered" &&
                        profile.ProcessName == game.ProcessName);
                    if (existingProfile != null)
                    {
                        existingProfile.ExecutablePath = game.ExecutablePath;
                        existingProfile.InstallationDirectory = game.InstallationDirectory;
                    }
                }

                if (existingProfile == null)
                {
                    repository.AddOrUpdateProfile(game);
                    continue;
                }

                existingProfile.Launcher = game.Launcher;
                existingProfile.DiscoverySource = "AutoDiscovered";
                existingProfile.LastDiscoveredAt = DateTime.Now;
                if (string.IsNullOrEmpty(existingProfile.ExecutablePath))
                    existingProfile.ExecutablePath = game.ExecutablePath;
                repository.AddOrUpdateProfile(existingProfile);
            }
        }

        private static string NormalizeGameKey(string exePath, string processName)
        {
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                try
                {
                    return Path.GetFullPath(exePath).ToLowerInvariant();
                }
                catch { }
            }
            return (processName ?? string.Empty).ToLowerInvariant();
        }
    }
}
