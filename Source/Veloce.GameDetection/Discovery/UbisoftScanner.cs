using Microsoft.Win32;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public sealed class UbisoftScanner : IGameScanner
{
    private const string Catalog = @"SOFTWARE\Ubisoft\Launcher\Installs";
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    public string LauncherName => "Ubisoft Connect";

    public Task<List<GameProfile>> ScanAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var games = new List<GameProfile>();
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var catalog = machine.OpenSubKey(Catalog);
                if (catalog == null) continue;
                using var sameView = machine.OpenSubKey(Uninstall);
                using var otherMachine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view == RegistryView.Registry32 ? RegistryView.Registry64 : RegistryView.Registry32);
                using var otherView = otherMachine.OpenSubKey(Uninstall);
                foreach (var id in catalog.GetSubKeyNames())
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        using var entry = catalog.OpenSubKey(id);
                        using var display = sameView?.OpenSubKey($"Uplay Install {id}") ?? otherView?.OpenSubKey($"Uplay Install {id}");
                        if (ReadInstalledGame(display?.GetValue("DisplayName") as string, entry?.GetValue("InstallDir") as string, display?.GetValue("DisplayIcon") as string) is { } p)
                            games.Add(p);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    { Logger.Warning($"Could not read Ubisoft install {id}: {ex.Message}", "GameDiscovery"); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { Logger.Warning($"Could not open Ubisoft registry catalog ({view}): {ex.Message}", "GameDiscovery"); }
        }
        return games.DistinctBy(g => g.ExecutablePath, StringComparer.OrdinalIgnoreCase).ToList();
    }, ct);

    internal static GameProfile? ReadInstalledGame(string? title, string? directory, string? icon)
    {
        if (string.IsNullOrWhiteSpace(icon)) return null;
        int sep = icon.LastIndexOf(',');
        string exe = (sep >= 0 && int.TryParse(icon.AsSpan(sep + 1), out _) ? icon[..sep] : icon).Trim().Trim('"');
        if (!Path.IsPathFullyQualified(exe)) return null;
        string name = Path.GetFileNameWithoutExtension(exe);
        if (ExecutableCandidate.IsAuxiliary(exe) || name.Equals("UbisoftConnect", StringComparison.OrdinalIgnoreCase) || name.Equals("upc", StringComparison.OrdinalIgnoreCase))
            return null;
        return GogScanner.CreateProfile(title, directory, exe, "Ubisoft Connect");
    }
}
