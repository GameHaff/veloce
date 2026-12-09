using Microsoft.Win32;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public sealed class GogScanner : IGameScanner
{
    public string LauncherName => "GOG";

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var games = new List<GameProfile>();
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var catalog = machine.OpenSubKey(@"SOFTWARE\GOG.com\Games");
                if (catalog == null) continue;
                foreach (var id in catalog.GetSubKeyNames())
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        using var entry = catalog.OpenSubKey(id);
                        if (CreateProfile(entry?.GetValue("gameName") as string, entry?.GetValue("path") as string, entry?.GetValue("exe") as string) is { } p)
                            games.Add(p);
                    }
                    catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                    { Logger.Warning($"Could not read GOG install {id}: {ex.Message}", "GameDiscovery"); }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            { Logger.Warning($"Could not open GOG registry catalog ({view}): {ex.Message}", "GameDiscovery"); }
        }
        return games.DistinctBy(g => g.ExecutablePath, StringComparer.OrdinalIgnoreCase).ToList();
    }, ct);

    internal static GameProfile? CreateProfile(string? name, string? root, string? command, string launcher = "GOG")
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || string.IsNullOrWhiteSpace(command)) return null;
        try
        {
            string? directory = ExecutableCandidate.TryNormalizePath(root);
            if (directory == null || !Path.IsPathFullyQualified(directory)) return null;
            string token = ExtractExecutableToken(command);
            if (string.IsNullOrWhiteSpace(token)) return null;

            string executable = ExecutableCandidate.TryNormalizePath(Path.GetFullPath(token, directory)) ?? string.Empty;
            if (string.IsNullOrEmpty(executable)) return null;

            var relative = Path.GetRelativePath(directory, executable);
            if (Path.IsPathRooted(relative) || relative is "." or ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal) ||
                !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(executable))
                return null;

            return new GameProfile { Name = name, ExecutablePath = executable, ProcessName = Path.GetFileNameWithoutExtension(executable), InstallationDirectory = directory, Launcher = launcher, DiscoverySource = "AutoDiscovered" };
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static string ExtractExecutableToken(string command)
    {
        string trimmed = command.Trim();
        if (trimmed.StartsWith('"') && trimmed.IndexOf('"', 1) is > 1 and int endQuote) return trimmed[1..endQuote];
        for (int from = 0; from < trimmed.Length;)
        {
            int idx = trimmed.IndexOf(".exe", from, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) break;
            int after = idx + 4;
            if (after == trimmed.Length || char.IsWhiteSpace(trimmed[after])) return trimmed[..after].Trim('"');
            from = after;
        }
        return trimmed.Trim('"');
    }
}
