using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using Veloce.Core.Logging;

namespace Veloce.Cleaner.Modules
{
    internal static class SafeDirectoryCleaner
    {
        internal static (long Bytes, long Files) ScanDirectory(string rootDirectory) =>
            ScanDirectory(rootDirectory, fileNameFilter: null);

        // Scans only files whose name satisfies fileNameFilter (null = all files).
        // The filter is matched against the file name only, never the full path.
        internal static (long Bytes, long Files) ScanDirectory(string rootDirectory, Func<string, bool>? fileNameFilter)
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
                                if (IsWithinRoot(fullRoot, subDir.FullName))
                                    stack.Push(subDir);
                            }
                            else if (entry is FileInfo file)
                            {
                                if (fileNameFilter != null && !fileNameFilter(file.Name))
                                    continue;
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

        internal static CleanerCleanSummary CleanDirectory(string rootDirectory) =>
            CleanDirectory(rootDirectory, fileNameFilter: null);

        // Deletes only files whose name satisfies fileNameFilter (null = all files).
        // A failed delete is classified by reason and recorded in FailedFiles and
        // SkippedByReason; it never throws. Reparse points are never followed or
        // deleted, and directories outside the normalized root are never entered.
        internal static CleanerCleanSummary CleanDirectory(string rootDirectory, Func<string, bool>? fileNameFilter)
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
                                if (!IsWithinRoot(fullRoot, subDir.FullName))
                                    continue;
                                childDirectories.Add(subDir);
                                stack.Push(subDir);
                            }
                            else if (entry is FileInfo file)
                            {
                                if (fileNameFilter != null && !fileNameFilter(file.Name))
                                    continue;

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
                            {
                                summary.FailedFiles++;
                                summary.AddSkipped(ClassifySkipReason(ex));
                            }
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
                        if (dir.Exists && !IsReparsePoint(dir) && IsWithinRoot(fullRoot, dir.FullName))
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

        // Classifies a benign delete failure so the completion banner can explain
        // why files were skipped. On Windows a sharing/lock violation surfaces as
        // an IOException with HRESULT 0x80070020 / 0x80070021; any other IOException
        // during delete is also a file-in-use style failure in practice, so it maps
        // to Locked as well. Access problems surface as UnauthorizedAccessException
        // or SecurityException.
        internal static string ClassifySkipReason(Exception ex)
        {
            if (ex is UnauthorizedAccessException or SecurityException)
                return CleanerCleanSummary.ReasonAccessDenied;
            if (ex is PathTooLongException)
                return CleanerCleanSummary.ReasonOther;
            if (ex is IOException)
                // On Windows a sharing/lock violation surfaces as an IOException
                // (HRESULT 0x80070020 / 0x80070021); any other IOException raised
                // while deleting is likewise a file that could not be removed
                // right now, so it maps to Locked as well.
                return CleanerCleanSummary.ReasonLocked;
            return CleanerCleanSummary.ReasonOther;
        }

        // True when candidate is the root itself or lives strictly underneath it
        // after both paths are normalized. Guards against ".." segments and
        // symlink escapes even if a reparse point slipped past the attribute check.
        internal static bool IsWithinRoot(string rootDirectory, string candidatePath)
        {
            string root = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string candidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(root, candidate, StringComparison.OrdinalIgnoreCase))
                return true;
            return candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || candidate.StartsWith(root + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsReparsePoint(FileSystemInfo info) =>
            (info.Attributes & FileAttributes.ReparsePoint) != 0;

        private static bool IsBenignFsException(Exception ex) =>
            ex is IOException or UnauthorizedAccessException or SecurityException or PathTooLongException;
    }
}
