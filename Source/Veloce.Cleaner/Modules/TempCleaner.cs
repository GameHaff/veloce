using System;
using System.IO;
using System.Threading.Tasks;
using Veloce.Core.Logging;

namespace Veloce.Cleaner.Modules
{
    public class TempCleaner : ICleanerModule
    {
        private readonly string _directory;
        public TempCleaner() : this(Path.GetTempPath()) { }
        public TempCleaner(string directory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(directory);
            _directory = Path.GetFullPath(directory);
        }

        public string Name => "User Temp Files";
        public string Description => "Cleans temporary files and caches stored in user %TEMP% directory.";

        public Task<CleanerCategoryResult> ScanAsync()
        {
            return Task.Run(() =>
            {
                long bytes = 0;
                int count = 0;
                string tempDir = _directory;

                try
                {
                    if (Directory.Exists(tempDir))
                    {
                        var dirInfo = new DirectoryInfo(tempDir);
                        foreach (var file in dirInfo.EnumerateFiles("*", SearchOption.AllDirectories))
                        {
                            try
                            {
                                bytes += file.Length;
                                count++;
                            }
                            catch { }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warning($"TempCleaner scan warning: {ex.Message}", "Cleaner");
                }

                return new CleanerCategoryResult
                {
                    CategoryName = Name,
                    Description = Description,
                    BytesTotal = bytes,
                    FileCount = count
                };
            });
        }

        public Task<CleanerCleanSummary> CleanAsync()
        {
            return Task.Run(() =>
            {
                long deletedBytes = 0;
                int deletedFiles = 0;
                int failedFiles = 0;
                string tempDir = _directory;

                if (Directory.Exists(tempDir))
                {
                    var dirInfo = new DirectoryInfo(tempDir);
                    foreach (var file in dirInfo.EnumerateFiles("*", SearchOption.TopDirectoryOnly))
                    {
                        try
                        {
                            long len = file.Length;
                            file.Delete();
                            deletedBytes += len;
                            deletedFiles++;
                        }
                        catch
                        {
                            failedFiles++;
                        }
                    }

                    foreach (var subDir in dirInfo.EnumerateDirectories("*", SearchOption.TopDirectoryOnly))
                    {
                        try
                        {
                            subDir.Delete(true);
                        }
                        catch { }
                    }
                }

                return new CleanerCleanSummary
                {
                    DeletedBytes = deletedBytes,
                    DeletedFiles = deletedFiles,
                    FailedFiles = failedFiles
                };
            });
        }
    }
}
