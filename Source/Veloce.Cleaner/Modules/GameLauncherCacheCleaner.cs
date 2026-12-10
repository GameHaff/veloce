using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules
{
    // Cleans only web / temporary cache paths of Steam, Discord and Epic Games.
    // Game installs, saves, login tokens, session data, manifests and personal
    // settings are never enumerated: only the whitelisted cache subdirectories
    // below are passed to the directory cleaner.
    //   Steam:   <install>\htmlcache, <install>\appcache\httpcache
    //   Discord: %APPDATA%\discord\Cache\Cache_Data, Code Cache, GPUCache
    //   Epic:    %LOCALAPPDATA%\EpicGamesLauncher\Saved\webcache*
    // Never touched: steamapps, userdata, ssfn*, config, Local Storage,
    // Session Storage, settings.json, manifests.
    public class GameLauncherCacheCleaner : ICleanerModule
    {
        private readonly string? _steamInstallOverride;
        private readonly string? _roamingAppDataOverride;
        private readonly string? _localAppDataOverride;

        public GameLauncherCacheCleaner() : this(null, null, null) { }

        internal GameLauncherCacheCleaner(string? steamInstallOverride, string? roamingAppDataOverride, string? localAppDataOverride)
        {
            _steamInstallOverride = steamInstallOverride;
            _roamingAppDataOverride = roamingAppDataOverride;
            _localAppDataOverride = localAppDataOverride;
        }

        public string Name => "Game Launcher Cache";
        public string Description => "Cleans Steam, Discord and Epic Games web and temporary caches only.";

        private string RoamingAppData => string.IsNullOrWhiteSpace(_roamingAppDataOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
            : _roamingAppDataOverride;

        private string LocalAppData => string.IsNullOrWhiteSpace(_localAppDataOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : _localAppDataOverride;

        // A directory only counts as a Steam install when steam.exe is present
        // in it, so a stray folder named "Steam" is never treated as one.
        private string? ResolveSteamInstallDir()
        {
            if (!string.IsNullOrWhiteSpace(_steamInstallOverride))
                return File.Exists(Path.Combine(_steamInstallOverride, "steam.exe"))
                    ? _steamInstallOverride
                    : null;

            foreach (var baseDir in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            })
            {
                if (string.IsNullOrWhiteSpace(baseDir))
                    continue;
                string candidate = Path.Combine(baseDir, "Steam");
                if (File.Exists(Path.Combine(candidate, "steam.exe")))
                    return candidate;
            }
            return null;
        }

        private IEnumerable<string> GetCacheDirectories()
        {
            string? steam = ResolveSteamInstallDir();
            if (steam != null)
            {
                yield return Path.Combine(steam, "htmlcache");
                yield return Path.Combine(steam, "appcache", "httpcache");
            }

            string discord = Path.Combine(RoamingAppData, "discord");
            yield return Path.Combine(discord, "Cache", "Cache_Data");
            yield return Path.Combine(discord, "Code Cache");
            yield return Path.Combine(discord, "GPUCache");

            string epicSaved = Path.Combine(LocalAppData, "EpicGamesLauncher", "Saved");
            if (Directory.Exists(epicSaved))
            {
                foreach (var dir in Directory.EnumerateDirectories(epicSaved, "webcache*"))
                {
                    // Only directories directly under Saved whose name starts with
                    // "webcache" (webcache, webcache_4430, ...). Anything else in
                    // Saved (logs, config) is never enumerated.
                    string name = Path.GetFileName(dir);
                    if (name.StartsWith("webcache", StringComparison.OrdinalIgnoreCase))
                        yield return dir;
                }
            }
        }

        public Task<CleanerCategoryResult> ScanAsync()
        {
            return Task.Run(() =>
            {
                long bytes = 0;
                long count = 0;
                foreach (var dir in GetCacheDirectories())
                {
                    var (dirBytes, dirCount) = SafeDirectoryCleaner.ScanDirectory(dir);
                    bytes += dirBytes;
                    count += dirCount;
                }

                return new CleanerCategoryResult
                {
                    CategoryName = Name,
                    Description = Description,
                    BytesTotal = bytes,
                    FileCount = count,
                    IsSelected = false
                };
            });
        }

        public Task<CleanerCleanSummary> CleanAsync()
        {
            return Task.Run(() =>
            {
                var total = new CleanerCleanSummary();
                foreach (var dir in GetCacheDirectories())
                    total.Add(SafeDirectoryCleaner.CleanDirectory(dir));
                return total;
            });
        }
    }
}
