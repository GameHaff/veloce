using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.PowerBroker;
using Veloce.Core.Storage;

namespace Veloce.Cleaner.Modules;

internal static class SafeDirectoryCleaner
{
    internal static Task<CleanerCategoryResult> ScanModuleAsync(string name, string description, Func<string> resolveRoot, bool explicitSelection = false, bool selected = true, string searchPattern = "*", TimeSpan? minFileAge = null, bool excludeLockedOnScan = false) =>
        Task.Run(() =>
        {
            var (bytes, count) = ScanDirectory(resolveRoot(), searchPattern, minFileAge, excludeLockedOnScan);
            return new CleanerCategoryResult
            {
                CategoryName = name, Description = description, BytesTotal = bytes, FileCount = count,
                RequiresExplicitSelection = explicitSelection, IsSelected = selected
            };
        });

    internal static Task<CleanerCleanSummary> CleanModuleAsync(Func<string> resolveRoot, string searchPattern = "*", TimeSpan? minFileAge = null) =>
        Task.Run(() => CleanDirectory(resolveRoot(), searchPattern, minFileAge));

    internal static (long Bytes, long Files) ScanDirectory(string rootDirectory, string searchPattern = "*", TimeSpan? minFileAge = null, bool excludeLockedOnScan = false)
    {
        long bytes = 0, files = 0;
        if (!TryGetSafeRoot(rootDirectory, out var rootInfo)) return (0, 0);
        string? veloceBase = GetVeloceBasePath();
        string? veloceExtractDir = GetVeloceTempExtractPath();
        DateTime? utcCutoff = minFileAge is { TotalSeconds: > 0 } age ? DateTime.UtcNow - age : null;
        try
        {
            var stack = new Stack<DirectoryInfo>();
            stack.Push(rootInfo!);
            while (stack.Count > 0)
            {
                var currentDir = stack.Pop();
                if (ShouldSkipDirectory(currentDir, veloceBase, veloceExtractDir)) continue;
                foreach (var subDir in SafeEnumerateDirectories(currentDir))
                    stack.Push(subDir);
                foreach (var file in SafeEnumerateFiles(currentDir, searchPattern))
                {
                    try
                    {
                        if (ShouldSkipCandidate(file, utcCutoff, checkLock: excludeLockedOnScan)) continue;
                        bytes += file.Length;
                        files++;
                    }
                    catch (Exception ex) when (IsBenignFsException(ex)) { }
                }
            }
        }
        catch (Exception ex) when (IsBenignFsException(ex)) { Logger.Warning($"Cleaner scan warning for [{rootDirectory}]: {ex.Message}", "Cleaner"); }
        return (bytes, files);
    }

    internal static CleanerCleanSummary CleanDirectory(string rootDirectory, string searchPattern = "*", TimeSpan? minFileAge = null)
    {
        var summary = new CleanerCleanSummary();
        if (!TryGetSafeRoot(rootDirectory, out var rootInfo)) return summary;
        string? veloceBase = GetVeloceBasePath();
        string? veloceExtractDir = GetVeloceTempExtractPath();
        DateTime? utcCutoff = minFileAge is { TotalSeconds: > 0 } age ? DateTime.UtcNow - age : null;
        try
        {
            var stack = new Stack<DirectoryInfo>();
            var childDirectories = new List<DirectoryInfo>();
            stack.Push(rootInfo!);
            while (stack.Count > 0)
            {
                var currentDir = stack.Pop();
                if (ShouldSkipDirectory(currentDir, veloceBase, veloceExtractDir)) continue;
                foreach (var subDir in SafeEnumerateDirectories(currentDir))
                {
                    if (ShouldSkipDirectory(subDir, veloceBase, veloceExtractDir)) continue;
                    childDirectories.Add(subDir);
                    stack.Push(subDir);
                }
                foreach (var file in SafeEnumerateFiles(currentDir, searchPattern))
                {
                    try
                    {
                        if (ShouldSkipCandidate(file, utcCutoff, checkLock: false)) continue;
                        long length = 0;
                        try { length = file.Length; } catch { }
                        DeleteFileSafe(file);
                        summary.DeletedBytes += length;
                        summary.DeletedFiles++;
                    }
                    catch (Exception ex) when (IsBenignFsException(ex)) { summary.FailedFiles++; }
                }
            }
            for (int i = childDirectories.Count - 1; i >= 0; i--)
            {
                var dir = childDirectories[i];
                try { dir.Refresh(); if (dir.Exists && !IsReparsePoint(dir) && !IsInsideDirectory(dir.FullName, veloceBase) && !IsInsideDirectory(dir.FullName, veloceExtractDir)) dir.Delete(recursive: false); }
                catch (Exception ex) when (IsBenignFsException(ex)) { }
            }
        }
        catch (Exception ex) when (IsBenignFsException(ex)) { Logger.Warning($"Cleaner cleanup warning for [{rootDirectory}]: {ex.Message}", "Cleaner"); }
        return summary;
    }

    private static bool ShouldSkipCandidate(FileInfo file, DateTime? utcCutoff, bool checkLock)
    {
        if (IsReparsePoint(file)) return true;

        // Stage 1: zero-open metadata/name pre-filter to avoid Defender/I/O overhead on large %TEMP% dirs.
        string name = file.Name;
        if (name.StartsWith("~$", StringComparison.Ordinal) ||
            name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".lck", StringComparison.OrdinalIgnoreCase))
            return true;

        if (utcCutoff.HasValue && file.LastWriteTimeUtc > utcCutoff.Value)
            return true;

        if (!checkLock) return false;

        // Stage 2: lightweight exclusive open probe only for remaining candidates.
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (Exception ex) when (IsBenignFsException(ex))
        {
            return true;
        }
    }

    private static void DeleteFileSafe(FileInfo file)
    {
        try
        {
            file.Delete();
        }
        catch (UnauthorizedAccessException)
        {
            file.Refresh();
            if (!file.Exists || IsReparsePoint(file) || !file.IsReadOnly) throw;
            file.IsReadOnly = false;
            file.Delete();
        }
    }

    private static readonly EnumerationOptions SafeEnumOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private static List<DirectoryInfo> SafeEnumerateDirectories(DirectoryInfo dir)
    {
        var results = new List<DirectoryInfo>();
        try
        {
            using var enumerator = dir.EnumerateDirectories("*", SafeEnumOptions).GetEnumerator();
            while (true)
            {
                try { if (!enumerator.MoveNext()) break; results.Add(enumerator.Current); }
                catch (Exception ex) when (IsBenignFsException(ex)) { break; }
            }
        }
        catch (Exception ex) when (IsBenignFsException(ex)) { }
        return results;
    }

    private static List<FileInfo> SafeEnumerateFiles(DirectoryInfo dir, string searchPattern)
    {
        var results = new List<FileInfo>();
        try
        {
            using var enumerator = dir.EnumerateFiles(searchPattern, SafeEnumOptions).GetEnumerator();
            while (true)
            {
                try { if (!enumerator.MoveNext()) break; results.Add(enumerator.Current); }
                catch (Exception ex) when (IsBenignFsException(ex)) { break; }
            }
        }
        catch (Exception ex) when (IsBenignFsException(ex)) { }
        return results;
    }

    private static bool ShouldSkipDirectory(DirectoryInfo dir, string? veloceBase, string? veloceExtractDir)
    {
        try
        {
            dir.Refresh();
            if (!dir.Exists || IsReparsePoint(dir)) return true;
            return IsInsideDirectory(dir.FullName, veloceBase) || IsInsideDirectory(dir.FullName, veloceExtractDir);
        }
        catch (Exception ex) when (IsBenignFsException(ex)) { return true; }
    }

    private static string? GetVeloceBasePath()
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(VeloceDataPaths.GetBaseDirectory())); }
        catch { return null; }
    }

    private static string? GetVeloceTempExtractPath()
    {
        try
        {
            string baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (!IsInsideDirectory(baseDir, tempRoot)) return null;
            string relative = Path.GetRelativePath(tempRoot, baseDir);
            string[] segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            return segments.Any(s => string.Equals(s, ".net", StringComparison.OrdinalIgnoreCase)) ? baseDir : null;
        }
        catch { return null; }
    }

    private static bool IsInsideDirectory(string candidate, string? protectedRoot)
    {
        if (string.IsNullOrWhiteSpace(protectedRoot)) return false;
        string norm = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        return string.Equals(norm, protectedRoot, StringComparison.OrdinalIgnoreCase) ||
               norm.StartsWith(protectedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryGetSafeRoot(string rootDirectory, out DirectoryInfo? info)
    {
        info = null;
        if (string.IsNullOrWhiteSpace(rootDirectory) || !Path.IsPathFullyQualified(rootDirectory)) return false;
        try
        {
            string fullRoot = Path.GetFullPath(rootDirectory);
            if (!Directory.Exists(fullRoot)) return false;
            string? pathRoot = Path.GetPathRoot(fullRoot);
            string trimmedRoot = Path.TrimEndingDirectorySeparator(fullRoot);
            if (!string.IsNullOrEmpty(pathRoot) && string.Equals(trimmedRoot, Path.TrimEndingDirectorySeparator(pathRoot), StringComparison.OrdinalIgnoreCase))
                return false;
            foreach (var special in new[]
            {
                Environment.SpecialFolder.Windows, Environment.SpecialFolder.System,
                Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86
            })
            {
                string specialPath = Environment.GetFolderPath(special);
                if (!string.IsNullOrWhiteSpace(specialPath) &&
                    string.Equals(trimmedRoot, Path.TrimEndingDirectorySeparator(Path.GetFullPath(specialPath)), StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            if (PowerBrokerProtocol.HasReparsePointInPath(fullRoot)) return false;
            var rootInfo = new DirectoryInfo(fullRoot);
            if (IsReparsePoint(rootInfo)) return false;
            info = rootInfo;
            return true;
        }
        catch (Exception ex) when (IsBenignFsException(ex)) { return false; }
    }

    private static bool IsReparsePoint(FileSystemInfo info) => (info.Attributes & FileAttributes.ReparsePoint) != 0;
    private static bool IsBenignFsException(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException or PathTooLongException or ArgumentException or NotSupportedException;
}
