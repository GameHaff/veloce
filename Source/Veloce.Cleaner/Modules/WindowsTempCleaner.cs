using System;
using System.IO;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules
{
    public class WindowsTempCleaner : ICleanerModule
    {
        public string Name => "Windows System Temp";
        public string Description => "Cleans temporary system logs and installer caches in C:\\Windows\\Temp.";

        public Task<CleanerCategoryResult> ScanAsync()
        {
            return Task.Run(() =>
            {
                long bytes = 0;
                int count = 0;
                string winTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");

                try
                {
                    if (Directory.Exists(winTemp))
                    {
                        var dirInfo = new DirectoryInfo(winTemp);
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
                catch { }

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
                string winTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");

                if (Directory.Exists(winTemp))
                {
                    var dirInfo = new DirectoryInfo(winTemp);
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
