using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public class NexonScanner : IGameScanner
{
    private static readonly (string Name, string Exe)[] KnownGames =
    [
        ("MapleStory", @"C:\Nexon\Maple\MapleStory.exe"), ("MapleStory", @"C:\Nexon\MapleStory\MapleStory.exe"),
        ("Sudden Attack", @"C:\Nexon\SuddenAttack\SuddenAttack.exe"), ("Dungeon & Fighter", @"C:\Nexon\DNF\DNF.exe"),
        ("Mabinogi", @"C:\Nexon\Mabinogi\Client.exe"), ("KartRider: Drift", @"C:\Nexon\KartDrift\KartDrift.exe"),
        ("The First Descendant", @"C:\Nexon\M1\M1.exe")
    ];

    public string LauncherName => "Nexon";

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => ExecutableCandidate.RunScanAsync(LauncherName, ct, list =>
    {
        ExecutableCandidate.AddKnownExecutables(list, LauncherName, KnownGames, normalize: true, ct);
        ExecutableCandidate.ScanDirectoryRoots(list, LauncherName, [@"C:\Nexon"], ct);
    });
}
