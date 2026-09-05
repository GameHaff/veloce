using System;
using System.Diagnostics;
using Veloce.Core.Models;

namespace Veloce.Core.Recovery;

public enum SessionOwnerState { Alive, Ended, Unknown }

public static class SessionOwner
{
    public static void Capture(SnapshotRecord snapshot)
    {
        using var process = Process.GetCurrentProcess();
        snapshot.OwnerProcessId = process.Id;
        snapshot.OwnerStartTimeUtc = process.StartTime.ToUniversalTime();
        snapshot.OwnerExecutablePath = Environment.ProcessPath;
    }

    // Read-only identity check. Access failures are unknown, never evidence of a crash.
    public static SessionOwnerState Probe(SnapshotRecord snapshot)
    {
        if (snapshot.OwnerProcessId == null || snapshot.OwnerStartTimeUtc == null ||
            string.IsNullOrWhiteSpace(snapshot.OwnerExecutablePath)) return SessionOwnerState.Unknown;
        try
        {
            using var process = Process.GetProcessById(snapshot.OwnerProcessId.Value);
            if (process.HasExited) return SessionOwnerState.Ended;
            if (process.StartTime.ToUniversalTime() != snapshot.OwnerStartTimeUtc) return SessionOwnerState.Ended;
            var path = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(path)) return SessionOwnerState.Unknown;
            return string.Equals(path, snapshot.OwnerExecutablePath, StringComparison.OrdinalIgnoreCase)
                ? SessionOwnerState.Alive : SessionOwnerState.Ended;
        }
        catch (ArgumentException) { return SessionOwnerState.Ended; }
        catch (Exception) { return SessionOwnerState.Unknown; }
    }
}
