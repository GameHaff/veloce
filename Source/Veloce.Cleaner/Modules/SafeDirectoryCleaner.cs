using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Threading.Tasks;
using Veloce.Core.Logging;

namespace Veloce.Cleaner.Modules;

internal static class SafeDirectoryCleaner
{
    internal static Task<CleanerCategoryResult> ScanModuleAsync(string name, string description, Func<string> resolveRoot, bool explicitSelection = false, bool selected = true) =>
        Task.Run(() =>
        {
            var (bytes, count) = ScanDirectory(resolveRoot());
            return new CleanerCategoryResult
            {
                CategoryName = name, Description = description, BytesTotal = bytes, FileCount = count,
                RequiresExplicitSelection = explicitSelection, IsSelected = selected
            };
        });

    internal static Task<CleanerCleanSummary> CleanModuleAsync(Func<string> resolveRoot) =>
        Task.Run(() => CleanDirectory(resolveRoot()));

    internal static (long Bytes, long Files) ScanDirectory(string rootDirectory)
    {
        long bytes = 0, files = 0;
        if (!TryGetSafeRoot(rootDirectory, out var rootInfo)) return (0, 0);
        try
        {
            var stack = new Stack<DirectoryInfo>();
            stack.Push(rootInfo!);
            while (stack.Count > 0)
            {
                IEnumerable<FileSystemInfo> entries;
                try { entries = stack.Pop().EnumerateFileSystemInfos("*", SearchOption.TopDirectoryOnly); }
                catch (Exception ex) when (IsBenignFsException(ex)) { continue; }
                foreach (var entry in entries)
                {
                    try
                    {
                        if (IsReparsePoint(entry)) continue;
                        if (entry is DirectoryInfo subDir) stack.Push(subDir);
                        else if (entry is FileInfo file) { bytes += file.Length; files++; }
                    }
                    catch (Exception ex) when (IsBenignFsException(ex)) { }
                }
            }
        }
        catch (Exception ex) when (IsBenignFsException(ex)) { Logger.Warning($"Cleaner scan warning for [{rootDirectory}]: {ex.Message}", "Cleaner"); }
        return (bytes, files);
    }

    internal static CleanerCleanSummary CleanDirectory(string rootDirectory)
    {
        var summary = new CleanerCleanSummary();
        if (!TryGetSafeRoot(rootDirectory, out var rootInfo)) return summary;
        try
        {
            var stack = new Stack<DirectoryInfo>();
            var childDirectories = new List<DirectoryInfo>();
            stack.Push(rootInfo!);
            while (stack.Count > 0)
            {
                IEnumerable<FileSystemInfo> entries;
                try { entries = stack.Pop().EnumerateFileSystemInfos("*", SearchOption.TopDirectoryOnly); }
                catch (Exception ex) when (IsBenignFsException(ex)) { continue; }
                foreach (var entry in entries)
                {
                    try
                    {
                        if (IsReparsePoint(entry)) continue;
                        if (entry is DirectoryInfo subDir) { childDirectories.Add(subDir); stack.Push(subDir); }
                        else if (entry is FileInfo file)
                        {
                            long length = 0;
                            try { length = file.Length; } catch { }
                            try { if (file.IsReadOnly) file.IsReadOnly = false; } catch { }
                            file.Delete();
                            summary.DeletedBytes += length;
                            summary.DeletedFiles++;
                        }
                    }
                    catch (Exception ex) when (IsBenignFsException(ex)) { if (entry is FileInfo) summary.FailedFiles++; }
                }
            }
            for (int i = childDirectories.Count - 1; i >= 0; i--)
            {
                var dir = childDirectories[i];
                try { dir.Refresh(); if (dir.Exists && !IsReparsePoint(dir)) dir.Delete(recursive: false); }
                catch (Exception ex) when (IsBenignFsException(ex)) { }
            }
        }
        catch (Exception ex) when (IsBenignFsException(ex)) { Logger.Warning($"Cleaner cleanup warning for [{rootDirectory}]: {ex.Message}", "Cleaner"); }
        return summary;
    }

    private static bool TryGetSafeRoot(string rootDirectory, out DirectoryInfo? info)
    {
        info = null;
        if (string.IsNullOrWhiteSpace(rootDirectory)) return false;
        try
        {
            string fullRoot = Path.GetFullPath(rootDirectory);
            if (!Directory.Exists(fullRoot)) return false;
            var rootInfo = new DirectoryInfo(fullRoot);
            if (IsReparsePoint(rootInfo)) return false;
            info = rootInfo;
            return true;
        }
        catch (Exception ex) when (IsBenignFsException(ex)) { return false; }
    }

    private static bool IsReparsePoint(FileSystemInfo info) => (info.Attributes & FileAttributes.ReparsePoint) != 0;
    private static bool IsBenignFsException(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException or PathTooLongException;
}
