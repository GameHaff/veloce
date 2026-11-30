using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public sealed class RobloxScanner : IGameScanner
{
    private readonly string _versions;
    public RobloxScanner() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "Versions")) { }

    internal RobloxScanner(string versions) => _versions = versions;
    public string LauncherName => "Roblox";

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        if (!Directory.Exists(_versions)) return [];
        var latest = Directory.EnumerateDirectories(_versions, "version-*")
            .TakeWhile(_ => !ct.IsCancellationRequested)
            .Select(directory => new FileInfo(Path.Combine(directory, "RobloxPlayerBeta.exe")))
            .Where(player => player.Exists)
            .OrderByDescending(player => player.LastWriteTimeUtc)
            .ThenBy(player => player.FullName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (latest == null || ct.IsCancellationRequested) return [];

        return new List<GameProfile>
        {
            new()
            {
                Name = "Roblox Player",
                ExecutablePath = latest.FullName,
                ProcessName = "RobloxPlayerBeta",
                InstallationDirectory = latest.DirectoryName!,
                Launcher = LauncherName,
                DiscoverySource = "AutoDiscovered"
            }
        };
    }, ct);
}
