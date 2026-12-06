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
                        var profile = CreateProfile(entry?.GetValue("gameName") as string, entry?.GetValue("path") as string,
                            entry?.GetValue("exe") as string);
                        if (profile != null) games.Add(profile);
                    }
                    catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                    {
                        Logger.Warning($"Could not read GOG install {id}: {ex.Message}", "GameDiscovery");
                    }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                Logger.Warning($"Could not open GOG registry catalog ({view}): {ex.Message}", "GameDiscovery");
            }
        }
        return games.DistinctBy(game => game.ExecutablePath, StringComparer.OrdinalIgnoreCase).ToList();
    }, ct);

    internal static GameProfile? CreateProfile(string? name, string? root, string? command, string launcher = "GOG")
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(root) ||
            !Path.IsPathFullyQualified(root) || string.IsNullOrWhiteSpace(command)) return null;
        try
        {
            string? directory = ExecutableCandidate.TryNormalizePath(root);
            if (directory == null || !Path.IsPathFullyQualified(directory)) return null;

            string token = ExtractExecutableToken(command);
            if (string.IsNullOrWhiteSpace(token)) return null;

            string executable = ExecutableCandidate.TryNormalizePath(Path.GetFullPath(token, directory)) ?? string.Empty;
            if (string.IsNullOrEmpty(executable)) return null;

            var relative = Path.GetRelativePath(directory, executable);
            if (Path.IsPathRooted(relative) || relative == "." || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal) ||
                !string.Equals(Path.GetExtension(executable), ".exe", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(executable)) return null;

            return new GameProfile
            {
                Name = name,
                ExecutablePath = executable,
                ProcessName = Path.GetFileNameWithoutExtension(executable),
                InstallationDirectory = directory,
                Launcher = launcher,
                DiscoverySource = "AutoDiscovered"
            };
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string ExtractExecutableToken(string command)
    {
        string trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1)
                return trimmed[1..endQuote];
        }

        int searchFrom = 0;
        while (searchFrom < trimmed.Length)
        {
            int exeIdx = trimmed.IndexOf(".exe", searchFrom, StringComparison.OrdinalIgnoreCase);
            if (exeIdx < 0) break;
            int afterExe = exeIdx + 4;
            if (afterExe == trimmed.Length || char.IsWhiteSpace(trimmed[afterExe]))
                return trimmed[..afterExe].Trim('"');
            searchFrom = afterExe;
        }

        return trimmed.Trim('"');
    }
}
