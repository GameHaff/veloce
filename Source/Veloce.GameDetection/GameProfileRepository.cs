using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Core.Storage;
using Veloce.GameDetection.Discovery;

namespace Veloce.GameDetection;

public enum GameProfileUpdateResult { Updated, NotFound, ChangedSinceReview, StorageFailed }

public class GameProfileRepository
{
    private readonly string _storageDirectory;
    private readonly string _storagePath;
    private readonly string _legacyStoragePath;
    private readonly List<GameProfile> _profiles = [];
    private readonly object _lock = new();

    public GameProfileRepository() : this(VeloceDataPaths.GetBaseDirectory()) { }

    internal GameProfileRepository(string directory)
    {
        _storageDirectory = directory;
        _storagePath = Path.Combine(directory, "games.json");
        _legacyStoragePath = Path.Combine(directory, "game_profiles.json");
        LoadProfiles();
    }

    public IReadOnlyList<GameProfile> GetAllProfiles()
    {
        lock (_lock) return _profiles.Select(p => p.Copy()).ToList();
    }

    public GameProfile? FindByProcessName(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return null;
        lock (_lock)
        {
            string clean = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(processName) : processName;
            return _profiles.FirstOrDefault(p =>
                p.ProcessName.Equals(clean, StringComparison.OrdinalIgnoreCase) ||
                p.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(p.ExecutablePath) && (
                    Path.GetFileNameWithoutExtension(p.ExecutablePath).Equals(clean, StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(p.ExecutablePath).Equals(processName, StringComparison.OrdinalIgnoreCase))))?.Copy();
        }
    }

    public void AddOrUpdateProfile(GameProfile profile)
    {
        lock (_lock)
        {
            NormalizePaths(profile);
            int index = _profiles.FindIndex(p => p.Id == profile.Id ||
                (!string.IsNullOrEmpty(p.ExecutablePath) && !string.IsNullOrEmpty(profile.ExecutablePath) &&
                 string.Equals(ExecutableCandidate.TryNormalizePath(p.ExecutablePath), ExecutableCandidate.TryNormalizePath(profile.ExecutablePath), StringComparison.OrdinalIgnoreCase)));
            if (index >= 0) _profiles[index] = profile.Copy();
            else _profiles.Add(profile.Copy());
            if (!SaveProfiles()) Logger.Warning($"Failed to persist game profile [{profile.Name}].", "GameDetection");
        }
    }

    internal int SaveCount { get; private set; }
    internal static readonly TimeSpan RecordPlayedMinSaveInterval = TimeSpan.FromSeconds(60);

    public int MergeProfiles(IEnumerable<GameProfile> discovered)
    {
        lock (_lock)
        {
            int changed = 0;
            var existingMap = new Dictionary<string, GameProfile>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in _profiles)
            {
                string k = NormalizeKey(p.ExecutablePath, p.ProcessName);
                if (!string.IsNullOrEmpty(k)) existingMap.TryAdd(k, p);
            }

            foreach (var game in discovered)
            {
                if (ExecutableCandidate.IsNonGameLauncherOrUtility(game.Name, game.ExecutablePath, game.ProcessName, game.InstallationDirectory))
                    continue;
                NormalizePaths(game);
                string key = NormalizeKey(game.ExecutablePath, game.ProcessName);
                existingMap.TryGetValue(key, out var existing);
                bool modified = false;

                if (existing == null && game.Launcher == "Riot" && game.Name == "VALORANT" && Path.GetDirectoryName(game.ExecutablePath) is { } gameDir)
                {
                    var oldPath = ExecutableCandidate.TryNormalizePath(Path.Combine(gameDir, "..", "..", "..", "VALORANT.exe"));
                    existing = _profiles.FirstOrDefault(p => !p.IsCustom && p.DiscoverySource == "AutoDiscovered" && p.Launcher == "Riot" &&
                        p.Name == "VALORANT" && oldPath != null && string.Equals(ExecutableCandidate.TryNormalizePath(p.ExecutablePath), oldPath, StringComparison.OrdinalIgnoreCase));
                    if (existing != null)
                    {
                        if (!string.Equals(existing.ExecutablePath, game.ExecutablePath, StringComparison.Ordinal) ||
                            !string.Equals(existing.ProcessName, game.ProcessName, StringComparison.Ordinal) ||
                            !string.Equals(existing.InstallationDirectory, game.InstallationDirectory, StringComparison.Ordinal))
                        {
                            (existing.ExecutablePath, existing.ProcessName, existing.InstallationDirectory) = (game.ExecutablePath, game.ProcessName, game.InstallationDirectory);
                            modified = true;
                        }
                    }
                }
                else if (existing == null && game.Launcher == "Roblox")
                {
                    existing = _profiles.FirstOrDefault(p => p.Launcher == "Roblox" && p.DiscoverySource == "AutoDiscovered" &&
                        p.ProcessName.Equals(game.ProcessName, StringComparison.OrdinalIgnoreCase));
                    if (existing != null)
                    {
                        if (!string.Equals(existing.ExecutablePath, game.ExecutablePath, StringComparison.Ordinal) ||
                            !string.Equals(existing.InstallationDirectory, game.InstallationDirectory, StringComparison.Ordinal))
                        {
                            (existing.ExecutablePath, existing.InstallationDirectory) = (game.ExecutablePath, game.InstallationDirectory);
                            modified = true;
                        }
                    }
                }

                if (existing == null)
                {
                    var copy = game.Copy();
                    _profiles.Add(copy);
                    if (!string.IsNullOrEmpty(key)) existingMap[key] = copy;
                    changed++;
                }
                else
                {
                    if (!string.Equals(existing.Launcher, game.Launcher, StringComparison.Ordinal))
                    {
                        existing.Launcher = game.Launcher;
                        modified = true;
                    }
                    if (!existing.IsCustom && !string.Equals(existing.DiscoverySource, "AutoDiscovered", StringComparison.Ordinal))
                    {
                        existing.DiscoverySource = "AutoDiscovered";
                        modified = true;
                    }
                    existing.LastDiscoveredAt = DateTime.Now;
                    if (string.IsNullOrEmpty(existing.ExecutablePath) && !string.IsNullOrEmpty(game.ExecutablePath))
                    {
                        existing.ExecutablePath = game.ExecutablePath;
                        modified = true;
                    }
                    if ((existing.KeepSessionAliveProcessNames == null || existing.KeepSessionAliveProcessNames.Count == 0) &&
                        game.KeepSessionAliveProcessNames is { Count: > 0 })
                    {
                        existing.KeepSessionAliveProcessNames = [.. game.KeepSessionAliveProcessNames];
                        modified = true;
                    }
                    if (modified) changed++;
                }
            }

            if (changed > 0 && !SaveProfiles()) Logger.Warning("Failed to save merged discovered game profiles.", "GameDetection");
            return changed;
        }
    }

    private static bool NormalizePaths(GameProfile profile)
    {
        bool changed = false;
        if (!string.IsNullOrWhiteSpace(profile.ExecutablePath) && ExecutableCandidate.TryNormalizePath(profile.ExecutablePath) is { } normExe &&
            !string.Equals(profile.ExecutablePath, normExe, StringComparison.Ordinal))
        {
            profile.ExecutablePath = normExe;
            changed = true;
        }
        if (!string.IsNullOrWhiteSpace(profile.InstallationDirectory) && ExecutableCandidate.TryNormalizePath(profile.InstallationDirectory) is { } normDir &&
            !string.Equals(profile.InstallationDirectory, normDir, StringComparison.Ordinal))
        {
            profile.InstallationDirectory = normDir;
            changed = true;
        }
        return changed;
    }

    private static string NormalizeKey(string? exePath, string? processName) =>
        ExecutableCandidate.TryNormalizePath(exePath) is { } normExe ? normExe.ToLowerInvariant() : (processName ?? string.Empty).Trim().ToLowerInvariant();

    public void DeleteProfile(string id)
    {
        lock (_lock)
        {
            _profiles.RemoveAll(p => p.Id == id);
            if (!SaveProfiles()) Logger.Warning($"Failed to persist game profile deletion [{id}].", "GameDetection");
        }
    }

    public GameProfileUpdateResult TryUpdateSettings(string id, GameProfileSettings expected, GameProfileSettings updated)
    {
        lock (_lock)
        {
            int index = _profiles.FindIndex(p => p.Id == id);
            if (index < 0) return GameProfileUpdateResult.NotFound;
            var current = _profiles[index];
            if (GameProfileSettings.From(current) != expected) return GameProfileUpdateResult.ChangedSinceReview;
            var proposed = _profiles.ToArray();
            proposed[index] = current.Copy();
            updated.ApplyTo(proposed[index]);
            if (!SaveProfiles(proposed)) return GameProfileUpdateResult.StorageFailed;
            updated.ApplyTo(current);
            return GameProfileUpdateResult.Updated;
        }
    }

    public void RecordPlayed(string profileId, DateTime when)
    {
        lock (_lock)
        {
            if (_profiles.Find(p => p.Id == profileId) is not { } profile) return;
            if (profile.LastPlayed != default && Math.Abs((when - profile.LastPlayed).TotalSeconds) < RecordPlayedMinSaveInterval.TotalSeconds)
                return;
            profile.LastPlayed = when;
            if (!SaveProfiles()) Logger.Warning($"Failed to persist LastPlayed timestamp for profile [{profileId}].", "GameDetection");
        }
    }

    private void LoadProfiles()
    {
        lock (_lock)
        {
            _profiles.Clear();
            bool storageExists = File.Exists(_storagePath);
            bool needsSave = !storageExists;
            bool transientReadError = false;
            string activePath = storageExists ? _storagePath : (File.Exists(_legacyStoragePath) ? _legacyStoragePath : _storagePath);
            if (File.Exists(activePath))
            {
                try
                {
                    foreach (var p in (JsonSerializer.Deserialize<List<GameProfile>>(File.ReadAllText(activePath)) ?? []).Where(x => x != null))
                    {
                        if (NormalizePaths(p)) needsSave = true;
                        _profiles.Add(p);
                    }
                }
                catch (JsonException ex)
                {
                    needsSave = true;
                    Logger.Error($"Corrupt games repository detected: {ex.Message}. Backing up and resetting.", "GameDetection");
                    try
                    {
                        string backup = Path.Combine(_storageDirectory, $"games.json.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}");
                        File.Move(activePath, backup, true);
                        Logger.Info($"Backed up corrupt games file to: {backup}", "GameDetection");
                    }
                    catch (Exception moveEx) { Logger.Warning($"Failed to back up corrupt games file [{activePath}]: {moveEx.Message}", "GameDetection"); }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    transientReadError = true;
                    Logger.Warning($"Could not read games repository temporarily (preserving file): {ex.Message}", "GameDetection");
                }
            }

            // Remove legacy auto-discovered launchers/utilities while preserving user-added custom profiles.
            int removedNonGames = _profiles.RemoveAll(p =>
                !p.IsCustom &&
                string.Equals(p.DiscoverySource, "AutoDiscovered", StringComparison.OrdinalIgnoreCase) &&
                ExecutableCandidate.IsNonGameLauncherOrUtility(p.Name, p.ExecutablePath, p.ProcessName, p.InstallationDirectory));
            if (removedNonGames > 0) needsSave = true;

            // Repair only the exact auto-discovery entry produced by older Riot scanners; keep ID and settings.
            foreach (var p in _profiles)
            {
                var path = (p.ExecutablePath ?? string.Empty).Replace('\\', '/');
                if (!p.IsCustom && p.DiscoverySource == "AutoDiscovered" && p.Launcher == "Riot" &&
                    p.Name == "Teamfight Tactics" && path.EndsWith("/League of Legends/Game/League of Legends.exe", StringComparison.OrdinalIgnoreCase))
                {
                    p.Name = "League of Legends";
                    needsSave = true;
                }
                if ((p.ProcessName.Equals("League of Legends", StringComparison.OrdinalIgnoreCase) ||
                     path.EndsWith("/League of Legends/Game/League of Legends.exe", StringComparison.OrdinalIgnoreCase)) &&
                    (p.KeepSessionAliveProcessNames == null || p.KeepSessionAliveProcessNames.Count == 0))
                {
                    p.KeepSessionAliveProcessNames = ["LeagueClient", "LeagueClientUx"];
                    needsSave = true;
                }
            }

            if (EnsureDefaultGameTemplates()) needsSave = true;
            if (needsSave && !transientReadError) SaveProfiles();
        }
    }

    private bool EnsureDefaultGameTemplates()
    {
        bool added = false;
        (string Name, string Proc, string Exe, string Launcher, string[] KeepAlive)[] defaults =
        [
            ("VALORANT", "VALORANT-Win64-Shipping", @"C:\Riot Games\VALORANT\live\ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe", "Riot", []),
            ("League of Legends", "League of Legends", @"C:\Riot Games\League of Legends\Game\League of Legends.exe", "Riot", ["LeagueClient", "LeagueClientUx"]),
            ("MapleStory", "MapleStory", @"C:\Nexon\Maple\MapleStory.exe", "Nexon", [])
        ];
        foreach (var (name, proc, exe, launcher, keepAlive) in defaults)
            if (!_profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || p.ProcessName.Equals(proc, StringComparison.OrdinalIgnoreCase)))
            {
                _profiles.Add(new GameProfile
                {
                    Name = name, ProcessName = proc, ExecutablePath = exe, Launcher = launcher,
                    DiscoverySource = "AutoDiscovered", ProfileType = PerformanceProfileType.Gaming,
                    KeepSessionAliveProcessNames = [.. keepAlive]
                });
                added = true;
            }
        return added;
    }

    private bool SaveProfiles(IReadOnlyCollection<GameProfile>? profiles = null)
    {
        string temporary = _storagePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(_storageDirectory);
            using (var stream = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, profiles ?? _profiles, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _storagePath, overwrite: true);
            SaveCount++;
            Logger.Info($"Saved {(profiles ?? _profiles).Count} game profiles to disk", "GameDetection");
            return true;
        }
        catch (Exception ex) { Logger.Error($"Failed to save game profiles: {ex.Message}", "GameDetection"); return false; }
        finally { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
