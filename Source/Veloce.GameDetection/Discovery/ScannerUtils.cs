using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery
{
    /// <summary>Shared helpers for launcher scanners.</summary>
    internal static class ScannerUtils
    {
        private static readonly string[] ExcludedExeFragments =
        {
            "crash", "unins", "redist", "setup", "install", "vcredist", "dxweb", "dotnet",
            "launcher", "updater", "patcher", "report", "helper", "easyanticheat",
            "battleye", "be_service", "cefprocess", "webhelper", "touchup", "cleanup"
        };

        public static bool IsExcludedExe(string path)
        {
            string name = Path.GetFileName(path).ToLowerInvariant();
            return ExcludedExeFragments.Any(name.Contains);
        }

        /// <summary>Returns the largest non-helper executable directly inside <paramref name="folder"/>.</summary>
        public static string? FindLargestExe(string folder, SearchOption option = SearchOption.TopDirectoryOnly)
        {
            try
            {
                var options = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = option == SearchOption.AllDirectories,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                return Directory.EnumerateFiles(folder, "*.exe", options)
                    .Where(e => !IsExcludedExe(e))
                    .Select(e => new FileInfo(e))
                    .OrderByDescending(f => f.Length)
                    .Select(f => f.FullName)
                    .FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Root folders of all ready fixed drives (C:\, D:\ ...).</summary>
        public static IEnumerable<string> FixedDriveRoots()
        {
            DriveInfo[] drives;
            try { drives = DriveInfo.GetDrives(); } catch { yield break; }

            foreach (var d in drives)
            {
                bool usable;
                try { usable = d.DriveType == DriveType.Fixed && d.IsReady; } catch { usable = false; }
                if (usable) yield return d.RootDirectory.FullName;
            }
        }

        public static GameProfile CreateProfile(string name, string exePath, string launcher, string? installDir = null, string? processName = null)
        {
            return new GameProfile
            {
                Name = name,
                ExecutablePath = exePath,
                ProcessName = processName ?? Path.GetFileNameWithoutExtension(exePath),
                Launcher = launcher,
                DiscoverySource = "AutoDiscovered",
                InstallationDirectory = installDir ?? Path.GetDirectoryName(exePath) ?? string.Empty,
                AutoBoost = true,
                AutoRestore = true,
                Priority = ProcessPriorityLevel.High,
                ProfileType = PerformanceProfileType.Gaming
            };
        }
    }
}
