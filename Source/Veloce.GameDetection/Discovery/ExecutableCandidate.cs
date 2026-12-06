using System;
using System.IO;

namespace Veloce.GameDetection.Discovery;

internal static class ExecutableCandidate
{
    // These directory scans cannot determine game identity from file size alone.
    // Avoid well-known helpers; a remaining candidate is still a heuristic.
    internal static bool IsAuxiliary(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        return name.Contains("crash", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("unins", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("redist", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("install", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("launcher", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("anticheat", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("anti-cheat", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("updater", StringComparison.OrdinalIgnoreCase);
    }

    internal static string? TryNormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim().Trim('"')));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return null;
        }
    }

    internal static string? TryResolveContainedPath(string? baseDirectory, string? childPath, bool requireExe = false)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory) || string.IsNullOrWhiteSpace(childPath)) return null;
        string trimmedChild = childPath.Trim().Trim('"');
        if (Path.IsPathRooted(trimmedChild)) return null;

        string? normalizedBase = TryNormalizePath(baseDirectory);
        if (normalizedBase == null || !Path.IsPathFullyQualified(normalizedBase)) return null;

        try
        {
            string resolved = Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmedChild, normalizedBase));
            string relative = Path.GetRelativePath(normalizedBase, resolved);
            if (relative == "." || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal) ||
                Path.IsPathRooted(relative))
            {
                return null;
            }
            if (requireExe && !string.Equals(Path.GetExtension(resolved), ".exe", StringComparison.OrdinalIgnoreCase))
                return null;
            return resolved;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return null;
        }
    }

    internal static long SafeFileLength(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }
        catch
        {
            return 0;
        }
    }
}
