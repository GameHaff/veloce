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
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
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
            repository.MergeProfiles(discovered);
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
