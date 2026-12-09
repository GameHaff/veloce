using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public sealed class RobloxScanner : IGameScanner
{
    private readonly string _versions;
    public RobloxScanner() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "Versions")) { }
    internal RobloxScanner(string versions) => _versions = versions;
    public string LauncherName => "Roblox";

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => Task.Run<List<GameProfile>>(() =>
    {
        if (!Directory.Exists(_versions)) return [];
        var latest = Directory.EnumerateDirectories(_versions, "version-*")
            .TakeWhile(_ => !ct.IsCancellationRequested)
            .Select(d => new FileInfo(Path.Combine(d, "RobloxPlayerBeta.exe")))
            .Where(p => p.Exists)
            .OrderByDescending(p => p.LastWriteTimeUtc).ThenBy(p => p.FullName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        return latest == null || ct.IsCancellationRequested ? [] : [new() { Name = "Roblox Player", ExecutablePath = latest.FullName, ProcessName = "RobloxPlayerBeta", InstallationDirectory = latest.DirectoryName!, Launcher = LauncherName, DiscoverySource = "AutoDiscovered" }];
    }, ct);
}
