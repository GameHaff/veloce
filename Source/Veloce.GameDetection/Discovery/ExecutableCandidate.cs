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
}
