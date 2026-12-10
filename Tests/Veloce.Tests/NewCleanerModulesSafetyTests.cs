using System;
using System.IO;
using System.Threading.Tasks;
using Veloce.Cleaner;
using Veloce.Cleaner.Modules;
using Xunit;

namespace Veloce.Tests
{
    public class NewCleanerModulesSafetyTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "VeloceCleanerTests_" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_root))
                    Directory.Delete(_root, recursive: true);
            }
            catch
            {
                // Best effort cleanup of the test fixture.
            }
        }

        private string WriteFile(string relativePath, string content = "x")
        {
            string full = Path.Combine(_root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return full;
        }

        private static bool Exists(string relativePath, string root) =>
            File.Exists(Path.Combine(root, relativePath));

        [Fact]
        public async Task WindowsErrorReports_CleansOnlyReportArchiveAndQueue()
        {
            string programData = Path.Combine(_root, "ProgramData");
            string localAppData = Path.Combine(_root, "LocalAppData");
            WriteFile(Path.Combine("ProgramData", "Microsoft", "Windows", "WER", "ReportArchive", "rep1", "report.wer"));
            WriteFile(Path.Combine("ProgramData", "Microsoft", "Windows", "WER", "ReportQueue", "rep2", "report.wer"));
            WriteFile(Path.Combine("LocalAppData", "Microsoft", "Windows", "WER", "ReportArchive", "rep3", "report.wer"));
            string other = WriteFile(Path.Combine("ProgramData", "Microsoft", "Windows", "WER", "Other", "keep.txt"));
            string unrelated = WriteFile(Path.Combine("ProgramData", "Microsoft", "Windows", "SomethingElse.txt"));

            var cleaner = new WindowsErrorReportsCleaner(programData, localAppData);
            var scan = await cleaner.ScanAsync();
            Assert.Equal(3, scan.FileCount);

            var summary = await cleaner.CleanAsync();
            Assert.Equal(3, summary.DeletedFiles);
            Assert.True(File.Exists(other), "Files outside ReportArchive/ReportQueue must not be deleted.");
            Assert.True(File.Exists(unrelated), "Unrelated files must not be deleted.");
        }

        [Fact]
        public async Task ThumbnailCache_DeletesOnlyCacheDbFiles()
        {
            string explorer = Path.Combine(_root, "Explorer");
            WriteFile(Path.Combine("Explorer", "thumbcache_1.db"));
            WriteFile(Path.Combine("Explorer", "thumbcache_idx.db"));
            WriteFile(Path.Combine("Explorer", "iconcache_3.db"));
            string notes = WriteFile(Path.Combine("Explorer", "notes.db"));
            string other = WriteFile(Path.Combine("Explorer", "other.txt"));
            string sub = WriteFile(Path.Combine("Explorer", "Sub", "thumbcache_9.db"));

            var cleaner = new ThumbnailCacheCleaner(explorer);
            var scan = await cleaner.ScanAsync();
            Assert.Equal(4, scan.FileCount);

            var summary = await cleaner.CleanAsync();
            Assert.Equal(4, summary.DeletedFiles);
            Assert.True(File.Exists(notes), "Non-cache .db files must not be deleted.");
            Assert.True(File.Exists(other), "Non-cache files must not be deleted.");
            Assert.False(File.Exists(sub), "Cache files in subdirectories are also cleaned.");
        }

        [Fact]
        public async Task BrowserCache_DeletesOnlyPureCacheDirs()
        {
            string localAppData = Path.Combine(_root, "LocalAppData");
            WriteFile(Path.Combine("LocalAppData", "Google", "Chrome", "User Data", "Default", "Cache", "Cache_Data", "data_0"));
            WriteFile(Path.Combine("LocalAppData", "Google", "Chrome", "User Data", "Default", "Code Cache", "js", "code_0"));
            WriteFile(Path.Combine("LocalAppData", "Google", "Chrome", "User Data", "Default", "GPUCache", "gpu_0"));
            WriteFile(Path.Combine("LocalAppData", "Microsoft", "Edge", "User Data", "Default", "Cache", "Cache_Data", "data_0"));
            string cookies = WriteFile(Path.Combine("LocalAppData", "Google", "Chrome", "User Data", "Default", "Cookies"));
            string loginData = WriteFile(Path.Combine("LocalAppData", "Google", "Chrome", "User Data", "Default", "Login Data"));
            string history = WriteFile(Path.Combine("LocalAppData", "Google", "Chrome", "User Data", "Default", "History"));
            string bookmarks = WriteFile(Path.Combine("LocalAppData", "Google", "Chrome", "User Data", "Default", "Bookmarks"));
            string localStorage = WriteFile(Path.Combine("LocalAppData", "Google", "Chrome", "User Data", "Default", "Local Storage", "leveldb", "log"));
            string indexedDb = WriteFile(Path.Combine("LocalAppData", "Google", "Chrome", "User Data", "Default", "IndexedDB", "db", "data"));
            string extensions = WriteFile(Path.Combine("LocalAppData", "Google", "Chrome", "User Data", "Default", "Extensions", "ext1", "manifest.json"));

            var cleaner = new BrowserCacheCleaner(localAppData, name => false);
            var scan = await cleaner.ScanAsync();
            Assert.Equal(4, scan.FileCount);

            var summary = await cleaner.CleanAsync();
            Assert.Equal(4, summary.DeletedFiles);
            Assert.Equal(0, summary.SkippedFiles);
            foreach (string mustKeep in new[] { cookies, loginData, history, bookmarks, localStorage, indexedDb, extensions })
                Assert.True(File.Exists(mustKeep), $"Must never be deleted: {mustKeep}");
        }

        [Fact]
        public async Task BrowserCache_RunningBrowserIsSkippedAndReported()
        {
            string localAppData = Path.Combine(_root, "LocalAppData");
            string chromeCache = WriteFile(Path.Combine("LocalAppData", "Google", "Chrome", "User Data", "Default", "Cache", "Cache_Data", "data_0"));
            string edgeCache = WriteFile(Path.Combine("LocalAppData", "Microsoft", "Edge", "User Data", "Default", "Cache", "Cache_Data", "data_0"));

            // Chrome is running, Edge is not.
            var cleaner = new BrowserCacheCleaner(localAppData, name => name == "chrome");
            var summary = await cleaner.CleanAsync();

            Assert.Equal(1, summary.DeletedFiles);
            Assert.Equal(1, summary.SkippedFiles);
            Assert.Equal(1, summary.SkippedByReason[CleanerCleanSummary.ReasonBrowserRunning]);
            Assert.Equal(1, summary.SkippedFileCount);
            Assert.True(File.Exists(chromeCache), "Running browser cache must be skipped, not deleted.");
            Assert.False(File.Exists(edgeCache), "Stopped browser cache must still be cleaned.");
        }

        [Fact]
        public async Task GameLauncherCache_DeletesOnlyWebCaches()
        {
            string steam = Path.Combine(_root, "Steam");
            WriteFile(Path.Combine("Steam", "steam.exe"));
            WriteFile(Path.Combine("Steam", "htmlcache", "page.html"));
            WriteFile(Path.Combine("Steam", "appcache", "httpcache", "blob"));
            string game = WriteFile(Path.Combine("Steam", "steamapps", "common", "Game", "game.exe"));
            string save = WriteFile(Path.Combine("Steam", "userdata", "123", "save.dat"));
            string ssfn = WriteFile(Path.Combine("Steam", "ssfn123456"));
            string config = WriteFile(Path.Combine("Steam", "config", "loginusers.vdf"));

            string roaming = Path.Combine(_root, "Roaming");
            WriteFile(Path.Combine("Roaming", "discord", "Cache", "Cache_Data", "data_0"));
            WriteFile(Path.Combine("Roaming", "discord", "Code Cache", "js", "code_0"));
            WriteFile(Path.Combine("Roaming", "discord", "GPUCache", "gpu_0"));
            string discordStorage = WriteFile(Path.Combine("Roaming", "discord", "Local Storage", "leveldb", "log"));
            string settings = WriteFile(Path.Combine("Roaming", "discord", "settings.json"));

            string localAppData = Path.Combine(_root, "LocalAppData");
            WriteFile(Path.Combine("LocalAppData", "EpicGamesLauncher", "Saved", "webcache", "index.html"));
            WriteFile(Path.Combine("LocalAppData", "EpicGamesLauncher", "Saved", "webcache_4430", "index.html"));
            string epicConfig = WriteFile(Path.Combine("LocalAppData", "EpicGamesLauncher", "Saved", "Config", "settings.ini"));
            string epicLogs = WriteFile(Path.Combine("LocalAppData", "EpicGamesLauncher", "Saved", "Logs", "launcher.log"));

            var cleaner = new GameLauncherCacheCleaner(steam, roaming, localAppData);
            var scan = await cleaner.ScanAsync();
            Assert.Equal(7, scan.FileCount);

            var summary = await cleaner.CleanAsync();
            Assert.Equal(7, summary.DeletedFiles);
            foreach (string mustKeep in new[] { game, save, ssfn, config, discordStorage, settings, epicConfig, epicLogs })
                Assert.True(File.Exists(mustKeep), $"Must never be deleted: {mustKeep}");
        }

        [Fact]
        public async Task GameLauncherCache_SteamWithoutExe_IsNotTreatedAsSteam()
        {
            string steam = Path.Combine(_root, "SteamNoExe");
            WriteFile(Path.Combine("SteamNoExe", "htmlcache", "page.html"));

            var cleaner = new GameLauncherCacheCleaner(steam, Path.Combine(_root, "Roaming"), Path.Combine(_root, "LocalAppData"));
            var scan = await cleaner.ScanAsync();
            Assert.Equal(0, scan.FileCount);

            var summary = await cleaner.CleanAsync();
            Assert.Equal(0, summary.DeletedFiles);
            Assert.True(File.Exists(Path.Combine(steam, "htmlcache", "page.html")));
        }

        [Fact]
        public void SafeDirectoryCleaner_IsWithinRoot_RejectsEscapes()
        {
            string root = Path.Combine(_root, "Root");
            Assert.True(SafeDirectoryCleaner.IsWithinRoot(root, root));
            Assert.True(SafeDirectoryCleaner.IsWithinRoot(root, Path.Combine(root, "Sub", "file.txt")));
            Assert.False(SafeDirectoryCleaner.IsWithinRoot(root, Path.Combine(_root, "RootEvil", "file.txt")));
            Assert.False(SafeDirectoryCleaner.IsWithinRoot(root, Path.Combine(root, "..", "Outside", "file.txt")));
        }

        [Fact]
        public void ClassifySkipReason_MapsExceptionTypes()
        {
            Assert.Equal(CleanerCleanSummary.ReasonLocked,
                SafeDirectoryCleaner.ClassifySkipReason(new IOException("sharing violation", unchecked((int)0x80070020))));
            Assert.Equal(CleanerCleanSummary.ReasonAccessDenied,
                SafeDirectoryCleaner.ClassifySkipReason(new UnauthorizedAccessException()));
            Assert.Equal(CleanerCleanSummary.ReasonOther,
                SafeDirectoryCleaner.ClassifySkipReason(new PathTooLongException()));
        }

        [Fact]
        public void SafeDirectoryCleaner_ReparsePointTargetIsNotCleaned()
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
                return;

            string outside = Path.Combine(_root, "Outside");
            string target = WriteFile(Path.Combine("Outside", "secret.txt"));
            string linkRoot = Path.Combine(_root, "LinkRoot");
            Directory.CreateDirectory(linkRoot);
            string linkPath = Path.Combine(linkRoot, "Link");
            try
            {
                Directory.CreateSymbolicLink(linkPath, outside);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // The test environment cannot create symlinks; nothing to verify.
                return;
            }

            var (bytes, count) = SafeDirectoryCleaner.ScanDirectory(linkRoot);
            Assert.Equal(0, count);
            Assert.Equal(0, bytes);

            var summary = SafeDirectoryCleaner.CleanDirectory(linkRoot);
            Assert.Equal(0, summary.DeletedFiles);
            Assert.True(File.Exists(target), "Symlink targets must never be deleted.");
        }

        [Fact]
        public void SafeDirectoryCleaner_LockedFileIsSkippedOnWindows()
        {
            string file = WriteFile(Path.Combine("Locked", "locked.txt"));
            using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            var summary = SafeDirectoryCleaner.CleanDirectory(Path.Combine(_root, "Locked"));

            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(0, summary.DeletedFiles);
                Assert.Equal(1, summary.FailedFiles);
                Assert.Equal(1, summary.SkippedByReason[CleanerCleanSummary.ReasonLocked]);
                Assert.True(File.Exists(file));
            }
            else
            {
                // POSIX filesystems allow deleting an open file; the only
                // cross-platform guarantee is that cleaning never throws.
                Assert.True(summary.DeletedFiles is 0 or 1);
            }
        }
    }
}
