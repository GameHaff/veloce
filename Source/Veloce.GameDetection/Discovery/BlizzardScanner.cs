using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public class BlizzardScanner : IGameScanner
{
    private static readonly (string Name, string Exe)[] KnownGames =
    [
        ("Overwatch 2", @"C:\Program Files (x86)\Overwatch\_retail_\Overwatch.exe"),
        ("Diablo IV", @"C:\Program Files (x86)\Diablo IV\Diablo IV.exe"),
        ("World of Warcraft", @"C:\Program Files (x86)\World of Warcraft\_retail_\Wow.exe"),
        ("StarCraft II", @"C:\Program Files (x86)\StarCraft II\Support64\SC2_x64.exe"),
        ("Hearthstone", @"C:\Program Files (x86)\Hearthstone\Hearthstone.exe")
    ];

    public string LauncherName => "Blizzard";

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => ExecutableCandidate.RunScanAsync(LauncherName, ct, list =>
        ExecutableCandidate.AddKnownExecutables(list, LauncherName, KnownGames, normalize: false, ct));
}
