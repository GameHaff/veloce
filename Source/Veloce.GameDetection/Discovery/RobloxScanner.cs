using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public sealed class RobloxScanner : IGameScanner
{
    private readonly string[] _versionRoots;

    public RobloxScanner()
    {
        var roots = new List<string>();
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData)) roots.Add(Path.Combine(localAppData, "Roblox", "Versions"));
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(pf86)) roots.Add(Path.Combine(pf86, "Roblox", "Versions"));
        _versionRoots = [.. roots];
    }

    internal RobloxScanner(string versions) => _versionRoots = [versions];
    public string LauncherName => "Roblox";

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => Task.Run<List<GameProfile>>(() =>
    {
        try
        {
            foreach (string root in _versionRoots)
            {
                if (ct.IsCancellationRequested) break;
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
                var latest = Directory.EnumerateDirectories(root, "version-*")
                    .TakeWhile(_ => !ct.IsCancellationRequested)
                    .Select(d => new FileInfo(Path.Combine(d, "RobloxPlayerBeta.exe")))
                    .Where(p => p.Exists)
                    .OrderByDescending(p => p.LastWriteTimeUtc).ThenBy(p => p.FullName, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
                if (latest != null && !ct.IsCancellationRequested)
                    return [new() { Name = "Roblox Player", ExecutablePath = latest.FullName, ProcessName = "RobloxPlayerBeta", InstallationDirectory = latest.DirectoryName!, Launcher = LauncherName, DiscoverySource = "AutoDiscovered" }];
            }
            return [];
        }
        catch (Exception ex) { Veloce.Core.Logging.Logger.Warning($"Roblox scan failed: {ex.Message}", "GameDiscovery"); return []; }
    }, ct);
}
