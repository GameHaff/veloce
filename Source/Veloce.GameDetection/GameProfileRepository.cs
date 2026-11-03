using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection
{
    public class GameProfileRepository
    {
        private static readonly string StorageDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Veloce");
        private static readonly string StoragePath = Path.Combine(StorageDir, "games.json");
        private static readonly string LegacyStoragePath = Path.Combine(StorageDir, "game_profiles.json");

        private readonly List<GameProfile> _profiles = new();
        private readonly object _lock = new();

        public GameProfileRepository()
        {
            LoadProfiles();
        }

        public IReadOnlyList<GameProfile> GetAllProfiles()
        {
            lock (_lock)
            {
                return _profiles.ToList();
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
                        Path.GetFileName(p.ExecutablePath).Equals(processName, StringComparison.OrdinalIgnoreCase))));
            }
        }

        public void AddOrUpdateProfile(GameProfile profile)
        {
            lock (_lock)
            {
                string newPath = NormalizePath(profile.ExecutablePath);
                int index = _profiles.FindIndex(p => p.Id == profile.Id ||
                    (newPath.Length > 0 && NormalizePath(p.ExecutablePath).Equals(newPath, StringComparison.OrdinalIgnoreCase)));

                if (index >= 0)
                {
                    _profiles[index] = profile;
                }
                else
                {
                    _profiles.Add(profile);
                }
                SaveProfiles();
            }
        }

        public void DeleteProfile(string id)
        {
            lock (_lock)
            {
                _profiles.RemoveAll(p => p.Id == id);
                SaveProfiles();
            }
        }

        private void LoadProfiles()
        {
            lock (_lock)
            {
                _profiles.Clear();
                string activePath = File.Exists(StoragePath) ? StoragePath : (File.Exists(LegacyStoragePath) ? LegacyStoragePath : StoragePath);
                bool isFirstRun = !File.Exists(activePath);

                if (File.Exists(activePath))
                {
                    try
                    {
                        string json = File.ReadAllText(activePath);
                        var loaded = JsonSerializer.Deserialize<List<GameProfile>>(json);
                        if (loaded != null && loaded.Count > 0)
                        {
                            _profiles.AddRange(loaded.Where(p => p != null));
                            MigrateLegacyProfiles();
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Error($"Corrupt games repository detected: {ex.Message}. Backing up and resetting.", "GameDetection");
                        try
                        {
                            string backup = Path.Combine(StorageDir, $"games.json.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}");
                            File.Move(activePath, backup, true);
                            Logger.Info($"Backed up corrupt games file to: {backup}", "GameDetection");
                        }
                        catch { }
                    }
                }

                // Seed popular game templates only on first run so that games the user deleted stay deleted.
                if (isFirstRun)
                {
                    EnsureDefaultGameTemplates();
                    SaveProfiles();
                }
            }
        }

        /// <summary>
        /// Older Riot discovery stored the VALORANT launcher stub ("VALORANT.exe") as the game process,
        /// which exits immediately after starting the real game binary. Point it at the real process.
        /// </summary>
        private void MigrateLegacyProfiles()
        {
            bool changed = false;
            foreach (var p in _profiles)
            {
                if (p.ProcessName.Equals("VALORANT", StringComparison.OrdinalIgnoreCase) &&
                    p.Launcher.Equals("Riot", StringComparison.OrdinalIgnoreCase))
                {
                    p.ProcessName = "VALORANT-Win64-Shipping";
                    changed = true;
                }
            }
            if (changed) SaveProfiles();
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
                    InstallationDirectory = @"C:\Riot Games\VALORANT\live",
                    Launcher = "Riot",
                    DiscoverySource = "AutoDiscovered",
                    Priority = ProcessPriorityLevel.High,
                    ProfileType = PerformanceProfileType.Gaming
                },
                new GameProfile
                {
                    Name = "League of Legends",
                    ProcessName = "League of Legends",
                    ExecutablePath = @"C:\Riot Games\League of Legends\Game\League of Legends.exe",
                    InstallationDirectory = @"C:\Riot Games\League of Legends",
                    Launcher = "Riot",
                    DiscoverySource = "AutoDiscovered",
                    Priority = ProcessPriorityLevel.High,
                    ProfileType = PerformanceProfileType.Gaming
                },
                new GameProfile
                {
                    Name = "MapleStory",
                    ProcessName = "MapleStory",
                    ExecutablePath = @"C:\Nexon\Maple\MapleStory.exe",
                    InstallationDirectory = @"C:\Nexon\Maple",
                    Launcher = "Nexon",
                    DiscoverySource = "AutoDiscovered",
                    Priority = ProcessPriorityLevel.High,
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

        private static string NormalizePath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try { return Path.GetFullPath(path); } catch { return path; }
        }

        private void SaveProfiles()
        {
            try
            {
                if (!Directory.Exists(StorageDir))
                {
                    Directory.CreateDirectory(StorageDir);
                }

                var options = new JsonSerializerOptions { WriteIndented = true };
                string json = JsonSerializer.Serialize(_profiles, options);
                string tempPath = StoragePath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, StoragePath, true);
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to save game profiles: {ex.Message}", "GameDetection");
            }
        }
    }
}
