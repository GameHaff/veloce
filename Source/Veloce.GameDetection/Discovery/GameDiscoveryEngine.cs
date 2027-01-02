using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public class DiscoveryProgress
{
    public string CurrentLauncher { get; set; } = string.Empty;
    public int TotalDiscoveredSoFar { get; set; }
    public bool IsFinished { get; set; }
}

public class GameDiscoveryEngine
{
    private readonly List<IGameScanner> _scanners =
    [
        new SteamScanner(), new EpicGamesScanner(), new RiotGamesScanner(), new NexonScanner(),
        new BlizzardScanner(), new EAScanner(), new GogScanner(), new RobloxScanner(), new UbisoftScanner(), new XboxScanner(),
        new HoYoPlayScanner(), new SubcultureGameScanner()
    ];

    public async Task<List<GameProfile>> DiscoverAllGamesAsync(IProgress<DiscoveryProgress>? progress = null, CancellationToken ct = default)
    {
        var discoveredMap = new Dictionary<string, GameProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var scanner in _scanners)
        {
            if (ct.IsCancellationRequested) break;
            progress?.Report(new DiscoveryProgress { CurrentLauncher = scanner.LauncherName, TotalDiscoveredSoFar = discoveredMap.Count });
            try
            {
                foreach (var game in await scanner.ScanAsync(ct))
                {
                    if (string.IsNullOrWhiteSpace(game.ExecutablePath)) continue;
                    if (ExecutableCandidate.IsNonGameLauncherOrUtility(game.Name, game.ExecutablePath, game.ProcessName, game.InstallationDirectory)) continue;
                    discoveredMap.TryAdd(NormalizeGameKey(game.ExecutablePath, game.ProcessName), game);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { Logger.Error($"Error scanning {scanner.LauncherName}: {ex.Message}", "GameDiscovery"); }
        }

        var finalList = discoveredMap.Values.ToList();
        progress?.Report(new DiscoveryProgress { CurrentLauncher = "Complete", TotalDiscoveredSoFar = finalList.Count, IsFinished = true });
        return finalList;
    }

    public void MergeDiscoveredIntoRepository(List<GameProfile> discovered, GameProfileRepository repository) => repository.MergeProfiles(discovered);

    private static string NormalizeGameKey(string exePath, string processName)
    {
        if (!string.IsNullOrWhiteSpace(exePath))
            try { return Path.GetFullPath(exePath).ToLowerInvariant(); } catch { }
        return (processName ?? string.Empty).ToLowerInvariant();
    }
}
