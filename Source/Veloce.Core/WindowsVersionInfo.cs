using System;

namespace Veloce.Core
{
    public static class WindowsVersionInfo
    {
        /// <summary>First Windows 11 build. Windows 11 still reports major version 10.</summary>
        public const int FirstWindows11Build = 22000;

        /// <summary>User-facing Windows name for an OS version, e.g. "Windows 11".</summary>
        public static string GetDisplayName(Version version)
        {
            if (version.Major == 10 && version.Build >= FirstWindows11Build) return "Windows 11";
            return $"Windows {version.Major}";
        }
    }
}
