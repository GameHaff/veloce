using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules
{
    // Cleans only the pure cache subdirectories of Chrome and Edge
    // (Cache\Cache_Data, Code Cache, GPUCache). Cookies, Login Data, Bookmarks,
    // History, Extensions, Local Storage and IndexedDB are never enumerated,
    // because only the whitelisted cache subdirectories are passed to the
    // directory cleaner. When the matching browser process is running, that
    // browser's cache is skipped entirely and reported as skipped (reason
    // BrowserRunning) so the UI can ask the user to close the browser.
    public class BrowserCacheCleaner : ICleanerModule
    {
        private readonly string? _localAppDataOverride;
        private readonly Func<string, bool> _isProcessRunning;

        public BrowserCacheCleaner() : this(null, null) { }

        internal BrowserCacheCleaner(string? localAppDataOverride, Func<string, bool>? isProcessRunning)
        {
            _localAppDataOverride = localAppDataOverride;
            _isProcessRunning = isProcessRunning ?? (name => Process.GetProcessesByName(name).Length > 0);
        }

        public string Name => "Browser Cache";
        public string Description => "Cleans Chrome and Edge pure cache data (never cookies, logins or history).";

        private string LocalAppData => string.IsNullOrWhiteSpace(_localAppDataOverride)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : _localAppDataOverride;

        private static IEnumerable<string> GetCacheSubdirectories(string userDataRoot)
        {
            yield return Path.Combine(userDataRoot, "Cache", "Cache_Data");
            yield return Path.Combine(userDataRoot, "Code Cache");
            yield return Path.Combine(userDataRoot, "GPUCache");
        }

        private IEnumerable<string> GetChromeCacheDirectories()
        {
            string userData = Path.Combine(LocalAppData, "Google", "Chrome", "User Data", "Default");
            foreach (var dir in GetCacheSubdirectories(userData))
                yield return dir;
        }

        private IEnumerable<string> GetEdgeCacheDirectories()
        {
            string userData = Path.Combine(LocalAppData, "Microsoft", "Edge", "User Data", "Default");
            foreach (var dir in GetCacheSubdirectories(userData))
                yield return dir;
        }

        public Task<CleanerCategoryResult> ScanAsync()
        {
            return Task.Run(() =>
            {
                long bytes = 0;
                long count = 0;
                foreach (var dir in GetChromeCacheDirectories())
                {
                    var (dirBytes, dirCount) = SafeDirectoryCleaner.ScanDirectory(dir);
                    bytes += dirBytes;
                    count += dirCount;
                }
                foreach (var dir in GetEdgeCacheDirectories())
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

                if (_isProcessRunning("chrome"))
                {
                    SkipBrowser(total, GetChromeCacheDirectories());
                }
                else
                {
                    foreach (var dir in GetChromeCacheDirectories())
                        total.Add(SafeDirectoryCleaner.CleanDirectory(dir));
                }

                if (_isProcessRunning("msedge"))
                {
                    SkipBrowser(total, GetEdgeCacheDirectories());
                }
                else
                {
                    foreach (var dir in GetEdgeCacheDirectories())
                        total.Add(SafeDirectoryCleaner.CleanDirectory(dir));
                }

                return total;
            });
        }

        // Counts the files that would have been cleaned and records them as
        // skipped (BrowserRunning) instead of attempting to delete them.
        private static void SkipBrowser(CleanerCleanSummary total, IEnumerable<string> directories)
        {
            foreach (var dir in directories)
            {
                var (_, count) = SafeDirectoryCleaner.ScanDirectory(dir);
                if (count > 0)
                {
                    total.SkippedFiles += count;
                    total.AddSkipped(CleanerCleanSummary.ReasonBrowserRunning, count);
                }
            }
        }
    }
}
