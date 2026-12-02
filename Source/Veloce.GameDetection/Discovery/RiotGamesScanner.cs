using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery
{
    public class RiotGamesScanner : IGameScanner
    {
        public string LauncherName => "Riot";
        private readonly string _riotRoot;

        public RiotGamesScanner() : this(@"C:\Riot Games") { }
        internal RiotGamesScanner(string riotRoot) => _riotRoot = riotRoot;

        public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var list = new List<GameProfile>();
                try
                {
                    var standardRiotGames = new[]
                    {
                        (Name: "VALORANT", ExePath: Path.Combine(_riotRoot, "VALORANT", "live", "ShooterGame", "Binaries", "Win64", "VALORANT-Win64-Shipping.exe")),
                        // League and TFT use this same executable; its path cannot identify the game mode.
                        (Name: "League of Legends", ExePath: Path.Combine(_riotRoot, "League of Legends", "Game", "League of Legends.exe"))
                    };

                    foreach (var (name, exePath) in standardRiotGames)
                    {
                        if (ct.IsCancellationRequested) break;
                        if (File.Exists(exePath))
                        {
                            list.Add(new GameProfile
                            {
                                Name = name,
                                ExecutablePath = exePath,
                                ProcessName = Path.GetFileNameWithoutExtension(exePath),
                                Launcher = "Riot",
                                DiscoverySource = "AutoDiscovered",
                                InstallationDirectory = Path.GetDirectoryName(exePath) ?? "",
                                AutoBoost = true,
                                AutoRestore = true,
                                Priority = ProcessPriorityLevel.High,
                                ProfileType = PerformanceProfileType.Gaming
                            });
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error($"Riot scan error: {ex.Message}", "GameDiscovery");
                }
                return list;
            }, ct);
        }
    }
}
