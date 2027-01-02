using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public class EAScanner : IGameScanner
{
    public string LauncherName => "EA";

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => ExecutableCandidate.RunScanAsync(LauncherName, ct, list =>
        ExecutableCandidate.ScanDirectoryRoots(list, LauncherName, [@"C:\Program Files\EA Games", @"C:\Program Files (x86)\Electronic Arts"], ct));
}
