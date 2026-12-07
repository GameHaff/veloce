using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection
{
    public enum GameProfileUpdateResult { Updated, NotFound, ChangedSinceReview, StorageFailed }

    public class GameProfileRepository
    {
        private static readonly string DefaultStorageDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Veloce");
        private readonly string _storageDirectory;
        private readonly string _storagePath;
        private readonly string _legacyStoragePath;

        private readonly List<GameProfile> _profiles = new();
        private readonly object _lock = new();

        public GameProfileRepository() : this(DefaultStorageDir) { }

        internal GameProfileRepository(string directory)
        {
            _storageDirectory = directory;
            _storagePath = Path.Combine(directory, "games.json");
            _legacyStoragePath = Path.Combine(directory, "game_profiles.json");
            LoadProfiles();
        }

        public IReadOnlyList<GameProfile> GetAllProfiles()
        {
            lock (_lock)
            {
                return _profiles.Select(p => p.Copy()).ToList();
            }
        }

        public GameProfile? FindByProcessName(string processName)
        {
            if (string.IsNullOrWhiteSpace(processName)) return null;

            lock (_lock)
            {
                string cleanProcName = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetFileNameWithoutExtension(processName)
                    : processName;

                return _profiles.FirstOrDefault(p => 
                    p.ProcessName.Equals(cleanProcName, StringComparison.OrdinalIgnoreCase) ||
                    p.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(p.ExecutablePath) && (
                        Path.GetFileNameWithoutExtension(p.ExecutablePath).Equals(cleanProcName, StringComparison.OrdinalIgnoreCase) ||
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
                     string.Equals(Discovery.ExecutableCandidate.TryNormalizePath(p.ExecutablePath),
                         Discovery.ExecutableCandidate.TryNormalizePath(profile.ExecutablePath), StringComparison.OrdinalIgnoreCase)));

                if (index >= 0)
                {
                    _profiles[index] = profile.Copy();
                }
                else
                {
                    _profiles.Add(profile.Copy());
                }
                if (!SaveProfiles())
                    Logger.Warning($"Failed to persist game profile [{profile.Name}].", "GameDetection");
            }
        }

        public int MergeProfiles(IEnumerable<GameProfile> discovered)
        {
            lock (_lock)
            {
                int changed = 0;
                var existingMap = new Dictionary<string, GameProfile>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in _profiles)
                {
                    string key = NormalizeKey(p.ExecutablePath, p.ProcessName);
                    if (!string.IsNullOrEmpty(key) && !existingMap.ContainsKey(key))
                        existingMap[key] = p;
                }

                foreach (var game in discovered)
                {
                    NormalizePaths(game);
                    string key = NormalizeKey(game.ExecutablePath, game.ProcessName);
                    existingMap.TryGetValue(key, out var existingProfile);

                    if (existingProfile == null && game.Launcher == "Riot" && game.Name == "VALORANT")
                    {
                        var gameDirectory = Path.GetDirectoryName(game.ExecutablePath);
                        if (gameDirectory != null)
                        {
                            var oldPath = Discovery.ExecutableCandidate.TryNormalizePath(
                                Path.Combine(gameDirectory, "..", "..", "..", "VALORANT.exe"));
                            existingProfile = _profiles.FirstOrDefault(profile => !profile.IsCustom &&
                                profile.DiscoverySource == "AutoDiscovered" && profile.Launcher == "Riot" &&
                                profile.Name == "VALORANT" && oldPath != null &&
                                string.Equals(Discovery.ExecutableCandidate.TryNormalizePath(profile.ExecutablePath),
                                    oldPath, StringComparison.OrdinalIgnoreCase));
                            if (existingProfile != null)
                            {
                                existingProfile.ExecutablePath = game.ExecutablePath;
                                existingProfile.ProcessName = game.ProcessName;
                                existingProfile.InstallationDirectory = game.InstallationDirectory;
                            }
                        }
                    }

                    if (existingProfile == null && game.Launcher == "Roblox")
                    {
                        existingProfile = _profiles.FirstOrDefault(profile =>
                            profile.Launcher == "Roblox" && profile.DiscoverySource == "AutoDiscovered" &&
                            string.Equals(profile.ProcessName, game.ProcessName, StringComparison.OrdinalIgnoreCase));
                        if (existingProfile != null)
                        {
                            existingProfile.ExecutablePath = game.ExecutablePath;
                            existingProfile.InstallationDirectory = game.InstallationDirectory;
                        }
                    }

                    if (existingProfile == null)
                    {
                        var copy = game.Copy();
                        _profiles.Add(copy);
                        if (!string.IsNullOrEmpty(key)) existingMap[key] = copy;
                        changed++;
                        continue;
                    }

                    existingProfile.Launcher = game.Launcher;
                    existingProfile.DiscoverySource = "AutoDiscovered";
                    existingProfile.LastDiscoveredAt = DateTime.Now;
                    if (string.IsNullOrEmpty(existingProfile.ExecutablePath))
                        existingProfile.ExecutablePath = game.ExecutablePath;
                    changed++;
                }

                if (changed > 0 && !SaveProfiles())
                    Logger.Warning("Failed to save merged discovered game profiles.", "GameDetection");

                return changed;
            }
        }

        private static void NormalizePaths(GameProfile profile)
        {
            if (!string.IsNullOrWhiteSpace(profile.ExecutablePath) &&
                Discovery.ExecutableCandidate.TryNormalizePath(profile.ExecutablePath) is { } normExe)
                profile.ExecutablePath = normExe;
            if (!string.IsNullOrWhiteSpace(profile.InstallationDirectory) &&
                Discovery.ExecutableCandidate.TryNormalizePath(profile.InstallationDirectory) is { } normDir)
                profile.InstallationDirectory = normDir;
        }

        private static string NormalizeKey(string? exePath, string? processName)
        {
            if (Discovery.ExecutableCandidate.TryNormalizePath(exePath) is { } normExe)
                return normExe.ToLowerInvariant();
            return (processName ?? string.Empty).Trim().ToLowerInvariant();
        }

        public void DeleteProfile(string id)
        {
            lock (_lock)
            {
                _profiles.RemoveAll(p => p.Id == id);
                if (!SaveProfiles())
                    Logger.Warning($"Failed to persist game profile deletion [{id}].", "GameDetection");
            }
        }

        public GameProfileUpdateResult TryUpdateSettings(string id, GameProfileSettings expected, GameProfileSettings updated)
        {
            lock (_lock)
            {
                int index = _profiles.FindIndex(profile => profile.Id == id);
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
                var profile = _profiles.Find(profile => profile.Id == profileId);
                if (profile == null) return;
                profile.LastPlayed = when;
                if (!SaveProfiles())
                    Logger.Warning($"Failed to persist LastPlayed timestamp for profile [{profileId}].", "GameDetection");
            }
        }

        private void LoadProfiles()
        {
            lock (_lock)
            {
                _profiles.Clear();
                string activePath = File.Exists(_storagePath) ? _storagePath : (File.Exists(_legacyStoragePath) ? _legacyStoragePath : _storagePath);

                if (File.Exists(activePath))
                {
                    try
                    {
                        string json = File.ReadAllText(activePath);
                        var loaded = JsonSerializer.Deserialize<List<GameProfile>>(json);
                        if (loaded != null && loaded.Count > 0)
                        {
                            foreach (var p in loaded)
                            {
                                NormalizePaths(p);
                                _profiles.Add(p);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Error($"Corrupt games repository detected: {ex.Message}. Backing up and resetting.", "GameDetection");
                        try
                        {
                            string backup = Path.Combine(_storageDirectory, $"games.json.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}");
                            File.Move(activePath, backup, true);
                            Logger.Info($"Backed up corrupt games file to: {backup}", "GameDetection");
                        }
                        catch { }
                    }
                }

                // Repair only the exact auto-discovery entry produced by older Riot scanners.
                // Keep its ID and settings because sessions and snapshots refer to the profile.
                foreach (var profile in _profiles)
                {
                    var path = (profile.ExecutablePath ?? string.Empty).Replace('\\', '/');
                    if (!profile.IsCustom && profile.DiscoverySource == "AutoDiscovered" && profile.Launcher == "Riot" &&
                        profile.Name == "Teamfight Tactics" &&
                        path.EndsWith("/League of Legends/Game/League of Legends.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        profile.Name = "League of Legends";
                    }
                }

                // Ensure default popular game templates are seeded if not present
                EnsureDefaultGameTemplates();
                SaveProfiles();
            }
        }

        private void EnsureDefaultGameTemplates()
        {
            var defaults = new List<GameProfile>
            {
                new GameProfile
                {
                    Name = "VALORANT",
                    ProcessName = "VALORANT-Win64-Shipping",
                    ExecutablePath = @"C:\Riot Games\VALORANT\live\ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe",
                    Launcher = "Riot",
                    DiscoverySource = "AutoDiscovered",
                    ProfileType = PerformanceProfileType.Gaming
                },
                new GameProfile
                {
                    Name = "League of Legends",
                    ProcessName = "League of Legends",
                    ExecutablePath = @"C:\Riot Games\League of Legends\Game\League of Legends.exe",
                    Launcher = "Riot",
                    DiscoverySource = "AutoDiscovered",
                    ProfileType = PerformanceProfileType.Gaming
                },
                new GameProfile
                {
                    Name = "MapleStory",
                    ProcessName = "MapleStory",
                    ExecutablePath = @"C:\Nexon\Maple\MapleStory.exe",
                    Launcher = "Nexon",
                    DiscoverySource = "AutoDiscovered",
                    ProfileType = PerformanceProfileType.Gaming
                }
            };

            foreach (var d in defaults)
            {
                if (!_profiles.Any(p => p.Name.Equals(d.Name, StringComparison.OrdinalIgnoreCase) ||
                                        p.ProcessName.Equals(d.ProcessName, StringComparison.OrdinalIgnoreCase)))
                {
                    _profiles.Add(d);
                }
            }
        }

        private bool SaveProfiles(IReadOnlyCollection<GameProfile>? profiles = null)
        {
            string temporary = _storagePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                if (!Directory.Exists(_storageDirectory))
                {
                    Directory.CreateDirectory(_storageDirectory);
                }

                var options = new JsonSerializerOptions { WriteIndented = true };
                using (var stream = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, profiles ?? _profiles, options);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, _storagePath, overwrite: true);
                Logger.Info($"Saved {(profiles ?? _profiles).Count} game profiles to disk", "GameDetection");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to save game profiles: {ex.Message}", "GameDetection");
                return false;
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
