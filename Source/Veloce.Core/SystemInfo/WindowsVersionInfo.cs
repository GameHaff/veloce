using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Veloce.Core.SystemInfo
{
    public sealed record WindowsBuildSnapshot(
        int Major,
        int Minor,
        int BuildNumber,
        int Revision,
        string DisplayVersion,
        Architecture ProcessArchitecture,
        Architecture OsArchitecture);

    public static class WindowsVersionInfo
    {
        private static Func<WindowsBuildSnapshot>? _overrideProvider;

        public static WindowsBuildSnapshot Current => _overrideProvider?.Invoke() ?? QueryHostSnapshot();

        public static int BuildNumber => Current.BuildNumber;
        public static int Revision => Current.Revision;
        public static Architecture ProcessArchitecture => Current.ProcessArchitecture;
        public static Architecture OsArchitecture => Current.OsArchitecture;
        public static bool IsArm64 => Current.OsArchitecture == Architecture.Arm64 || Current.ProcessArchitecture == Architecture.Arm64;

        public static bool IsWindows10_22H2OrLater => Current.Major >= 10 && Current.BuildNumber >= 19045;
        public static bool IsWindows11 => Current.Major >= 10 && Current.BuildNumber >= 22000;
        public static bool IsWindows11_22H2OrLater => Current.Major >= 10 && Current.BuildNumber >= 22621;
        public static bool IsWindows11_23H2OrLater => Current.Major >= 10 && Current.BuildNumber >= 22631;
        public static bool IsWindows11_24H2OrLater => Current.Major >= 10 && Current.BuildNumber >= 26100;
        public static bool IsWindows11_25H2OrLater => Current.Major >= 10 && Current.BuildNumber >= 26200;

        public static string ReleaseLabel
        {
            get
            {
                var snap = Current;
                if (snap.BuildNumber >= 26200) return "Windows 11 25H2";
                if (snap.BuildNumber >= 26100) return "Windows 11 24H2";
                if (snap.BuildNumber >= 22631) return "Windows 11 23H2";
                if (snap.BuildNumber >= 22621) return "Windows 11 22H2";
                if (snap.BuildNumber >= 22000) return "Windows 11";
                if (snap.BuildNumber >= 19045) return "Windows 10 22H2";
                if (!string.IsNullOrWhiteSpace(snap.DisplayVersion)) return $"Windows ({snap.DisplayVersion}, Build {snap.BuildNumber})";
                return $"Windows Build {snap.BuildNumber}";
            }
        }

        public static IDisposable OverrideForTesting(
            int buildNumber,
            int revision = 0,
            string displayVersion = "",
            Architecture? processArchitecture = null,
            Architecture? osArchitecture = null)
        {
            var previous = _overrideProvider;
            var snapshot = new WindowsBuildSnapshot(
                10,
                0,
                buildNumber,
                revision,
                displayVersion,
                processArchitecture ?? RuntimeInformation.ProcessArchitecture,
                osArchitecture ?? RuntimeInformation.OSArchitecture);
            _overrideProvider = () => snapshot;
            return new RestoreScope(previous);
        }

        private sealed class RestoreScope(Func<WindowsBuildSnapshot>? previous) : IDisposable
        {
            public void Dispose() => _overrideProvider = previous;
        }

        private static WindowsBuildSnapshot QueryHostSnapshot()
        {
            var version = Environment.OSVersion.Version;
            int build = version.Build;
            int ubr = 0;
            string displayVersion = string.Empty;

            if (OperatingSystem.IsWindows())
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                    if (key != null)
                    {
                        if (key.GetValue("CurrentBuildNumber") is string rawBuild && int.TryParse(rawBuild, out int parsedBuild))
                            build = Math.Max(build, parsedBuild);
                        if (key.GetValue("UBR") is int parsedUbr)
                            ubr = parsedUbr;
                        if (key.GetValue("DisplayVersion") is string dv)
                            displayVersion = dv;
                    }
                }
                catch
                {
                    // Fallback to Environment.OSVersion when registry query is unavailable.
                }
            }

            return new WindowsBuildSnapshot(
                version.Major,
                version.Minor,
                build,
                ubr,
                displayVersion,
                RuntimeInformation.ProcessArchitecture,
                RuntimeInformation.OSArchitecture);
        }
    }
}
