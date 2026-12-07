using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using Veloce.Core.Logging;

namespace Veloce.Cleaner.Modules
{
    internal static class SafeDirectoryCleaner
    {
        internal static (long Bytes, long Files) ScanDirectory(string rootDirectory)
        {
            long bytes = 0;
            long files = 0;

            if (string.IsNullOrWhiteSpace(rootDirectory))
                return (0, 0);

            try
            {
                string fullRoot = Path.GetFullPath(rootDirectory);
                if (!Directory.Exists(fullRoot))
                    return (0, 0);

                var rootInfo = new DirectoryInfo(fullRoot);
                if (IsReparsePoint(rootInfo))
                    return (0, 0);

                var stack = new Stack<DirectoryInfo>();
                stack.Push(rootInfo);

                while (stack.Count > 0)
                {
                    var current = stack.Pop();
                    IEnumerable<FileSystemInfo> entries;
                    try
                    {
                        entries = current.EnumerateFileSystemInfos("*", SearchOption.TopDirectoryOnly);
                    }
                    catch (Exception ex) when (IsBenignFsException(ex))
                    {
                        continue;
                    }

                    foreach (var entry in entries)
                    {
                        try
                        {
                            if (IsReparsePoint(entry))
                                continue;

                            if (entry is DirectoryInfo subDir)
                            {
                                stack.Push(subDir);
                            }
                            else if (entry is FileInfo file)
                            {
                                bytes += file.Length;
                                files++;
                            }
                        }
                        catch (Exception ex) when (IsBenignFsException(ex))
                        {
                        }
                    }
                }
            }
            catch (Exception ex) when (IsBenignFsException(ex))
            {
                Logger.Warning($"Cleaner scan warning for [{rootDirectory}]: {ex.Message}", "Cleaner");
            }

            return (bytes, files);
        }

        internal static CleanerCleanSummary CleanDirectory(string rootDirectory)
        {
            var summary = new CleanerCleanSummary();

            if (string.IsNullOrWhiteSpace(rootDirectory))
                return summary;

            try
            {
                string fullRoot = Path.GetFullPath(rootDirectory);
                if (!Directory.Exists(fullRoot))
                    return summary;

                var rootInfo = new DirectoryInfo(fullRoot);
                if (IsReparsePoint(rootInfo))
                    return summary;

                var stack = new Stack<DirectoryInfo>();
                var childDirectories = new List<DirectoryInfo>();
                stack.Push(rootInfo);

                while (stack.Count > 0)
                {
                    var current = stack.Pop();
                    IEnumerable<FileSystemInfo> entries;
                    try
                    {
                        entries = current.EnumerateFileSystemInfos("*", SearchOption.TopDirectoryOnly);
                    }
                    catch (Exception ex) when (IsBenignFsException(ex))
                    {
                        continue;
                    }

                    foreach (var entry in entries)
                    {
                        try
                        {
                            if (IsReparsePoint(entry))
                                continue;

                            if (entry is DirectoryInfo subDir)
                            {
                                childDirectories.Add(subDir);
                                stack.Push(subDir);
                            }
                            else if (entry is FileInfo file)
                            {
                                long length = 0;
                                try { length = file.Length; } catch { }
                                try
                                {
                                    if (file.IsReadOnly)
                                        file.IsReadOnly = false;
                                }
                                catch { }

                                file.Delete();
                                summary.DeletedBytes += length;
                                summary.DeletedFiles++;
                            }
                        }
                        catch (Exception ex) when (IsBenignFsException(ex))
                        {
                            if (entry is FileInfo)
                                summary.FailedFiles++;
                        }
                    }
                }

                // Prune now-empty child directories deepest-first without recursing into junctions.
                for (int i = childDirectories.Count - 1; i >= 0; i--)
                {
                    var dir = childDirectories[i];
                    try
                    {
                        dir.Refresh();
                        if (dir.Exists && !IsReparsePoint(dir))
                            dir.Delete(recursive: false);
                    }
                    catch (Exception ex) when (IsBenignFsException(ex))
                    {
                    }
                }
            }
            catch (Exception ex) when (IsBenignFsException(ex))
            {
                Logger.Warning($"Cleaner cleanup warning for [{rootDirectory}]: {ex.Message}", "Cleaner");
            }

            return summary;
        }

        private static bool IsReparsePoint(FileSystemInfo info) =>
            (info.Attributes & FileAttributes.ReparsePoint) != 0;

        private static bool IsBenignFsException(Exception ex) =>
            ex is IOException or UnauthorizedAccessException or SecurityException or PathTooLongException;
    }
}
