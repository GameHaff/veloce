using System;
using System.Collections.Generic;
using System.IO;

namespace Veloce.Cleaner.Modules
{
    /// <summary>
    /// Shared scan/clean logic for folder based cleaners. Inaccessible entries and reparse points
    /// (junctions/symlinks) are skipped so cleanup can never escape the target folder, and files touched
    /// within <see cref="MinFileAge"/> are left alone because a running installer or app may still need them.
    /// </summary>
    internal static class DirectoryCleaner
    {
        public static readonly TimeSpan MinFileAge = TimeSpan.FromHours(1);

        private static EnumerationOptions Options => new()
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        public static (long Bytes, int Count) Scan(IEnumerable<string> directories)
        {
            long bytes = 0;
            int count = 0;
            var cutoff = DateTime.Now - MinFileAge;

            foreach (var dir in directories)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (var file in new DirectoryInfo(dir).EnumerateFiles("*", Options))
                    {
                        try
                        {
                            if (file.LastWriteTime > cutoff) continue;
                            bytes += file.Length;
                            count++;
                        }
                        catch { }
                    }
                }
                catch { }
            }

            return (bytes, count);
        }

        public static CleanerCleanSummary Clean(IEnumerable<string> directories)
        {
            var summary = new CleanerCleanSummary();
            var cutoff = DateTime.Now - MinFileAge;

            foreach (var dir in directories)
            {
                if (!Directory.Exists(dir)) continue;
                var root = new DirectoryInfo(dir);

                try
                {
                    foreach (var file in root.EnumerateFiles("*", Options))
                    {
                        try
                        {
                            if (file.LastWriteTime > cutoff) continue;
                            long len = file.Length;
                            if (file.IsReadOnly) file.IsReadOnly = false;
                            file.Delete();
                            summary.DeletedBytes += len;
                            summary.DeletedFiles++;
                        }
                        catch
                        {
                            summary.FailedFiles++;
                        }
                    }
                }
                catch { }

                RemoveEmptyDirectories(root);
            }

            return summary;
        }

        private static void RemoveEmptyDirectories(DirectoryInfo root)
        {
            try
            {
                foreach (var sub in root.EnumerateDirectories("*", new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                }))
                {
                    RemoveEmptyDirectories(sub);
                    try
                    {
                        // Non-recursive delete: only succeeds when the folder is empty.
                        sub.Delete(false);
                    }
                    catch { }
                }
            }
            catch { }
        }
    }
}
