using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Veloce.Core.SystemInfo;

public sealed record WindowsBuildSnapshot(
    int Major, int Minor, int BuildNumber, int Revision, string DisplayVersion, Architecture ProcessArchitecture, Architecture OsArchitecture);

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
    public static bool IsWindows11_26H2OrLater => Current.Major >= 10 && Current.BuildNumber >= 26300;

    public static string ReleaseLabel => Current switch
    {
        { BuildNumber: >= 22000, DisplayVersion: var dv } when !string.IsNullOrWhiteSpace(dv) => $"Windows 11 {dv.Trim()}",
        { BuildNumber: >= 26300 } => "Windows 11 26H2",
        { BuildNumber: >= 26200 } => "Windows 11 25H2",
        { BuildNumber: >= 26100 } => "Windows 11 24H2",
        { BuildNumber: >= 22631 } => "Windows 11 23H2",
        { BuildNumber: >= 22621 } => "Windows 11 22H2",
        { BuildNumber: >= 22000 } => "Windows 11",
        { BuildNumber: >= 19041, DisplayVersion: var dv } when !string.IsNullOrWhiteSpace(dv) => $"Windows 10 {dv.Trim()}",
        { BuildNumber: >= 19045 } => "Windows 10 22H2",
        var s when !string.IsNullOrWhiteSpace(s.DisplayVersion) => $"Windows ({s.DisplayVersion.Trim()}, Build {s.BuildNumber})",
        var s => $"Windows Build {s.BuildNumber}"
    };

    public static IDisposable OverrideForTesting(
        int buildNumber, int revision = 0, string displayVersion = "", Architecture? processArchitecture = null, Architecture? osArchitecture = null)
    {
        var previous = _overrideProvider;
        var snap = new WindowsBuildSnapshot(10, 0, buildNumber, revision, displayVersion,
            processArchitecture ?? RuntimeInformation.ProcessArchitecture, osArchitecture ?? RuntimeInformation.OSArchitecture);
        _overrideProvider = () => snap;
        return new RestoreScope(previous);
    }

    private sealed class RestoreScope(Func<WindowsBuildSnapshot>? previous) : IDisposable
    {
        public void Dispose() => _overrideProvider = previous;
    }

    private static WindowsBuildSnapshot QueryHostSnapshot()
    {
        var ver = Environment.OSVersion.Version;
        int build = ver.Build, ubr = 0;
        string displayVersion = string.Empty;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                if (key?.GetValue("CurrentBuildNumber") is string rb && int.TryParse(rb, out int pb)) build = Math.Max(build, pb);
                if (key?.GetValue("UBR") is int pu) ubr = pu;
                if (key?.GetValue("DisplayVersion") is string dv) displayVersion = dv;
            }
            catch { }
        }
        return new WindowsBuildSnapshot(ver.Major, ver.Minor, build, ubr, displayVersion, RuntimeInformation.ProcessArchitecture, RuntimeInformation.OSArchitecture);
    }
}
