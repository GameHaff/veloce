using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public class RiotGamesScanner : IGameScanner
{
    public string LauncherName => "Riot";
    private readonly string _riotRoot;

    public RiotGamesScanner() : this(@"C:\Riot Games") { }
    internal RiotGamesScanner(string riotRoot) => _riotRoot = riotRoot;

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => ExecutableCandidate.RunScanAsync(LauncherName, ct, list =>
    {
        ExecutableCandidate.AddKnownExecutables(list, LauncherName,
        [
            ("VALORANT", Path.Combine(_riotRoot, "VALORANT", "live", "ShooterGame", "Binaries", "Win64", "VALORANT-Win64-Shipping.exe")),
            // League and TFT use this same executable; its path cannot identify the game mode.
            ("League of Legends", Path.Combine(_riotRoot, "League of Legends", "Game", "League of Legends.exe"))
        ], normalize: false, ct);

        foreach (var profile in list.Where(g => g.Name.Equals("League of Legends", StringComparison.OrdinalIgnoreCase)))
            profile.KeepSessionAliveProcessNames = ["LeagueClient", "LeagueClientUx"];
    });
}
