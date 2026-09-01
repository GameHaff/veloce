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

        public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default)
        {
            return Task.Run(() =>
            {
                var list = new List<GameProfile>();
                try
                {
                    var standardRiotGames = new[]
                    {
                        (Name: "VALORANT", ExePath: @"C:\Riot Games\VALORANT\live\VALORANT.exe", Process: "VALORANT-Win64-Shipping"),
                        (Name: "League of Legends", ExePath: @"C:\Riot Games\League of Legends\LeagueClient.exe", Process: "League of Legends"),
                        (Name: "Teamfight Tactics", ExePath: @"C:\Riot Games\League of Legends\Game\League of Legends.exe", Process: "League of Legends")
                    };

                    foreach (var (name, exePath, proc) in standardRiotGames)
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
