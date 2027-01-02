using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Veloce.Core.Logging;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.GameDetection;

public class GameDetectionEngine : IDisposable
{
    private readonly GameProfileRepository _profileRepo;
    private readonly Timer _scanTimer;
    private readonly object _monitoringGate = new();
    private sealed class TrackedGame(GameProfile profile, Process primaryProcess, GameSessionRecord session)
    {
        private volatile Process _process = primaryProcess;
        public GameProfile Profile { get; } = profile;
        public Process Process { get => _process; set => _process = value; }
        public GameSessionRecord Session { get; } = session;
        public Dictionary<int, Process> Processes { get; } = new() { [primaryProcess.Id] = primaryProcess };
        public bool IsInLobby { get; set; }
        public DateTime? LobbyEnteredUtc { get; set; }
    }
    private readonly Dictionary<int, TrackedGame> _trackedGames = [];
    private readonly Dictionary<string, TrackedGame> _trackedByProfile = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<TrackedGame> _launchedGames = [];
    private volatile TrackedGame[] _activeGames = [];
    private int _scanning;
    private volatile bool _isRunning;
    private volatile bool _discoveryEnabled;
    private bool _disposed;
    private int _intervalMs = 1000;

    internal Func<string, bool>? IsCompanionProcessRunningOverride { get; set; }
    internal Func<DateTime>? UtcNowProvider { get; set; }
    public int LobbyIdleRestoreMinutes { get; set; } = 30;

    private DateTime UtcNow() => UtcNowProvider?.Invoke() ?? DateTime.UtcNow;

    public GameProfile? ActiveGameProfile => _activeGames.FirstOrDefault()?.Profile;
    public Process? ActiveGameProcess => _activeGames.FirstOrDefault(g => !g.IsInLobby && g.Processes.Count > 0)?.Process;
    public string? ActiveSessionId => _activeGames.FirstOrDefault()?.Session.Id;
    public bool IsGameRunning => _activeGames.Any(g => !g.IsInLobby && g.Processes.Count > 0);
    public bool IsAnySessionInLobby => _activeGames.Any(g => g.IsInLobby);
    public GameProfile? LobbyGameProfile => _activeGames.FirstOrDefault(g => g.IsInLobby)?.Profile;
    public bool IsMonitoring => _isRunning;

    public (GameProfile Profile, Process Process, string SessionId)? GetActiveTarget(string? sessionId = null) =>
        _activeGames.FirstOrDefault(g => !g.IsInLobby && g.Processes.Count > 0 && (sessionId == null || g.Session.Id == sessionId)) is { } active
            ? (active.Profile, active.Process, active.Session.Id)
            : null;

    public (GameProfile Profile, string SessionId)[] GetActiveSessions() => _activeGames.Select(g => (g.Profile, g.Session.Id)).ToArray();

    public event Action<GameProfile, Process, GameSessionRecord>? GameStarted;
    public event Action<GameProfile, GameSessionRecord>? GameExited;
    public event Action<GameProfile, GameSessionRecord>? GameEnteredLobby;
    public event Action<GameProfile, Process, GameSessionRecord>? GameRejoinedFromLobby;
    public event Action<GameProfile, GameSessionRecord>? LobbyIdleTimeoutExpired;
    public event Action? MonitoringChanged;

    public GameDetectionEngine(GameProfileRepository profileRepo)
    {
        _profileRepo = profileRepo;
        _scanTimer = new Timer(OnScanTick, null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start(int intervalMs = 1000)
    {
        bool changed;
        lock (_monitoringGate)
        {
            if (_disposed) return;
            int clamped = Math.Max(1000, intervalMs);
            bool intervalChanged = _intervalMs != clamped;
            _intervalMs = clamped;
            if (_discoveryEnabled)
            {
                if (intervalChanged && _isRunning)
                    _scanTimer.Change(_intervalMs, _intervalMs);
                return;
            }
            _discoveryEnabled = true;
            changed = UpdateTimerLocked();
        }
        if (changed) NotifyMonitoringChanged();
    }

    public void Stop() => SetDiscoveryEnabled(false);

    public void SetDiscoveryEnabled(bool enabled)
    {
        bool changed;
        lock (_monitoringGate)
        {
            if (_disposed || _discoveryEnabled == enabled) return;
            _discoveryEnabled = enabled;
            changed = UpdateTimerLocked();
        }
        if (changed) NotifyMonitoringChanged();
    }

    public void EndLobbySessions()
    {
        lock (_monitoringGate)
        {
            var lobbyIds = _trackedByProfile.Where(kv => kv.Value.IsInLobby).Select(kv => kv.Key).ToArray();
            foreach (var id in lobbyIds)
            {
                if (_trackedByProfile.Remove(id, out var game))
                {
                    foreach (var p in game.Processes.Values)
                        try { p.Dispose(); } catch (ObjectDisposedException) { }
                    game.Processes.Clear();
                }
            }
            if (lobbyIds.Length > 0)
            {
                _activeGames = [.. _trackedByProfile.Values];
                UpdateTimerLocked();
            }
        }
    }

    public bool TrackLaunchedGame(GameProfile profile, Process process)
    {
        // Shell hand-off launchers may open a different executable or exit immediately.
        if (!profile.IsEnabled || !MatchesExecutable(profile, process)) return false;
        bool changed;
        lock (_monitoringGate)
        {
            if (_disposed) return false;
            _launchedGames.Enqueue(new(profile, process, NewSession(profile)));
            changed = UpdateTimerLocked();
        }
        if (changed) NotifyMonitoringChanged();
        return true;
    }

    private bool UpdateTimerLocked()
    {
        var needed = !_disposed && (_discoveryEnabled || _activeGames.Length > 0 || _launchedGames.Count > 0 || _scanning != 0);
        if (_isRunning == needed) return false;
        _isRunning = needed;
        _scanTimer.Change(needed ? 0 : Timeout.Infinite, needed ? _intervalMs : Timeout.Infinite);
        return true;
    }

    private void NotifyMonitoringChanged()
    {
        Logger.Info(_isRunning ? "Game detection engine started" : "Game detection engine stopped", "GameDetection");
        MonitoringChanged?.Invoke();
    }

    internal void RunScanTickForTesting() => OnScanTick(null);

    private void OnScanTick(object? state)
    {
        TrackedGame[] launches;
        lock (_monitoringGate)
        {
            if (!_isRunning || _disposed || _scanning != 0) return;
            _scanning = 1;
            launches = [.. _launchedGames];
            _launchedGames.Clear();
        }

        var consumedLaunches = new HashSet<TrackedGame>();
        var exitedSessions = new List<(int Pid, TrackedGame Game)>();
        var enteredLobby = new List<TrackedGame>();
        var timedOutLobby = new List<TrackedGame>();
        var procsToDispose = new List<Process>();
        try
        {
            var exitedPids = _trackedGames.Where(e => e.Value.Processes.TryGetValue(e.Key, out var proc) && HasExited(proc)).ToArray();
            var affectedGames = new Dictionary<TrackedGame, int>();
            foreach (var entry in exitedPids)
            {
                _trackedGames.Remove(entry.Key);
                var game = entry.Value;
                if (game.Processes.Remove(entry.Key, out var exitedProc))
                    procsToDispose.Add(exitedProc);
                affectedGames[game] = entry.Key;
            }

            foreach (var (game, lastExitedPid) in affectedGames)
            {
                if (game.Processes.Count > 0)
                {
                    if (!game.Processes.Values.Any(p => ReferenceEquals(p, game.Process)))
                        game.Process = game.Processes.Values.First();
                }
                else if (game.Profile.KeepSessionAliveProcessNames is { Count: > 0 } keepAlive &&
                         IsAnyCompanionRunning(keepAlive))
                {
                    game.IsInLobby = true;
                    game.LobbyEnteredUtc = UtcNow();
                    enteredLobby.Add(game);
                }
                else
                {
                    _trackedByProfile.Remove(game.Profile.Id);
                    exitedSessions.Add((lastExitedPid, game));
                }
            }

            // Re-evaluate sessions currently waiting in launcher/lobby.
            var lobbyGames = _trackedByProfile.Values.Where(g => g.IsInLobby).ToArray();
            var nowUtc = UtcNow();
            foreach (var lobbyGame in lobbyGames)
            {
                if (lobbyGame.Profile.KeepSessionAliveProcessNames is not { Count: > 0 } keepAlive || !IsAnyCompanionRunning(keepAlive))
                {
                    _trackedByProfile.Remove(lobbyGame.Profile.Id);
                    exitedSessions.Add((0, lobbyGame));
                }
                else if (LobbyIdleRestoreMinutes > 0 && lobbyGame.LobbyEnteredUtc.HasValue &&
                         (nowUtc - lobbyGame.LobbyEnteredUtc.Value) >= TimeSpan.FromMinutes(LobbyIdleRestoreMinutes))
                {
                    _trackedByProfile.Remove(lobbyGame.Profile.Id);
                    timedOutLobby.Add(lobbyGame);
                    exitedSessions.Add((0, lobbyGame));
                }
            }

            if (affectedGames.Count > 0 || lobbyGames.Length > 0)
                _activeGames = [.. _trackedByProfile.Values];

            // Register arrivals before reporting departures so a process swap keeps shared settings active.
            foreach (var launch in launches)
            {
                if (_trackedGames.TryGetValue(launch.Process.Id, out var existing))
                {
                    existing.Processes.TryGetValue(launch.Process.Id, out var existingProc);
                    if (!ReferenceEquals(launch.Process, existingProc)) launch.Process.Dispose();
                    consumedLaunches.Add(launch);
                }
                else if (HasExited(launch.Process))
                {
                    launch.Process.Dispose();
                    consumedLaunches.Add(launch);
                }
                else
                {
                    consumedLaunches.Add(launch);
                    Register(launch);
                }
            }

            if (_discoveryEnabled)
            {
                var profiles = _profileRepo.GetAllProfiles()
                    .Where(p => p.IsEnabled && !string.IsNullOrWhiteSpace(p.ProcessName))
                    .ToLookup(p => ProcessName(p.ProcessName), StringComparer.OrdinalIgnoreCase);
                if (profiles.Count > 0) DiscoverRunningGames(profiles);
            }

            _activeGames = [.. _trackedByProfile.Values];

            foreach (var lobby in enteredLobby)
            {
                if (!lobby.IsInLobby || !_trackedByProfile.ContainsKey(lobby.Profile.Id)) continue;
                Logger.Info($"Game '{lobby.Profile.Name}' entered lobby; keeping session active while companion launcher runs.", "GameDetection");
                try { GameEnteredLobby?.Invoke(lobby.Profile, lobby.Session); }
                catch (Exception ex) { Logger.Error($"GameEnteredLobby handler error for '{lobby.Profile.Name}': {ex.Message}", "GameDetection"); }
            }

            foreach (var timedOut in timedOutLobby)
            {
                Logger.Info($"Game '{timedOut.Profile.Name}' lobby idle timeout reached ({LobbyIdleRestoreMinutes}m); restoring session.", "GameDetection");
                try { LobbyIdleTimeoutExpired?.Invoke(timedOut.Profile, timedOut.Session); }
                catch (Exception ex) { Logger.Error($"LobbyIdleTimeoutExpired handler error for '{timedOut.Profile.Name}': {ex.Message}", "GameDetection"); }
            }

            foreach (var (pid, game) in exitedSessions)
            {
                Logger.Info($"Game process '{game.Profile.Name}' exited (PID: {pid})", "GameDetection");
                try { GameExited?.Invoke(game.Profile, new GameSessionRecord { Id = game.Session.Id, ProfileId = game.Profile.Id, DetectedAt = game.Session.DetectedAt, EndedAt = UtcNow() }); }
                catch (Exception ex) { Logger.Error($"GameExited handler error for '{game.Profile.Name}': {ex.Message}", "GameDetection"); }
            }
        }
        catch (Exception ex) { Logger.Error($"Game scan error: {ex.Message}", "GameDetection"); }
        finally
        {
            foreach (var launch in launches)
            {
                if (!consumedLaunches.Contains(launch))
                    try { launch.Process.Dispose(); } catch (ObjectDisposedException) { }
            }

            _activeGames = [.. _trackedByProfile.Values];
            foreach (var exitedProc in procsToDispose)
                try { exitedProc.Dispose(); } catch (ObjectDisposedException) { }

            bool changed = false;
            lock (_monitoringGate)
            {
                _scanning = 0;
                if (_disposed) DisposeProcessesLocked();
                else changed = UpdateTimerLocked();
            }
            if (changed) NotifyMonitoringChanged();
        }
    }

    private bool IsAnyCompanionRunning(IEnumerable<string> companionNames)
    {
        foreach (var raw in companionNames)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string clean = ProcessName(raw.Trim());
            if (IsCompanionProcessRunningOverride != null)
            {
                if (IsCompanionProcessRunningOverride(clean)) return true;
                continue;
            }
            try
            {
                var found = Process.GetProcessesByName(clean);
                bool any = found.Length > 0;
                foreach (var p in found) p.Dispose();
                if (any) return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException) { }
        }
        return false;
    }

    private void DiscoverRunningGames(ILookup<string, GameProfile> profiles)
    {
        using var processes = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
        var entry = new NativeMethods.PROCESSENTRY32 { Size = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32>() };
        if (processes.IsInvalid || !NativeMethods.Process32First(processes, ref entry)) return;
        do
        {
            if (!_discoveryEnabled) break;
            if (_trackedGames.ContainsKey(entry.ProcessId)) continue;
            if (TryTrack(entry.ProcessId, profiles[ProcessName(entry.ExecutableName ?? string.Empty)]) is { } tracked)
                Register(tracked);
        } while (NativeMethods.Process32Next(processes, ref entry));
    }

    private void Register(TrackedGame tracked)
    {
        // Group sibling PIDs of an already-tracked profile under the same session to avoid duplicate saves/logs.
        if (_trackedByProfile.TryGetValue(tracked.Profile.Id, out var activeSession))
        {
            if (activeSession.IsInLobby)
            {
                activeSession.IsInLobby = false;
                activeSession.LobbyEnteredUtc = null;
                activeSession.Process = tracked.Process;
                _trackedGames[tracked.Process.Id] = activeSession;
                activeSession.Processes[tracked.Process.Id] = tracked.Process;
                _activeGames = [.. _trackedByProfile.Values];
                Logger.Info($"Game '{activeSession.Profile.Name}' rejoined from lobby (PID: {tracked.Process.Id})", "GameDetection");
                try { GameRejoinedFromLobby?.Invoke(activeSession.Profile, tracked.Process, activeSession.Session); }
                catch (Exception ex) { Logger.Error($"GameRejoinedFromLobby handler error for '{activeSession.Profile.Name}': {ex.Message}", "GameDetection"); }
                return;
            }

            _trackedGames[tracked.Process.Id] = activeSession;
            if (!activeSession.Processes.TryAdd(tracked.Process.Id, tracked.Process) &&
                !ReferenceEquals(activeSession.Processes[tracked.Process.Id], tracked.Process))
            {
                try { tracked.Process.Dispose(); } catch (ObjectDisposedException) { }
            }
            return;
        }

        _trackedByProfile[tracked.Profile.Id] = tracked;
        _trackedGames[tracked.Process.Id] = tracked;
        _activeGames = [.. _trackedByProfile.Values];
        tracked.Profile.LastPlayed = DateTime.Now;
        try { _profileRepo.RecordPlayed(tracked.Profile.Id, tracked.Profile.LastPlayed); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Logger.Warning($"Could not update game history: {ex.Message}", "GameDetection"); }
        Logger.Info($"Game detected: '{tracked.Profile.Name}' (PID: {tracked.Process.Id})", "GameDetection");
        try { GameStarted?.Invoke(tracked.Profile, tracked.Process, tracked.Session); }
        catch (Exception ex) { Logger.Error($"GameStarted handler error for '{tracked.Profile.Name}': {ex.Message}", "GameDetection"); }
    }

    private static GameSessionRecord NewSession(GameProfile profile) => new() { ProfileId = profile.Id, DetectedAt = DateTime.UtcNow };

    private static bool MatchesExecutable(GameProfile profile, Process process)
    {
        try
        {
            if (process.HasExited) return false;
            string? profilePath = TryNormalizePath(profile.ExecutablePath), processPath = TryNormalizePath(GetProcessExecutablePath(process));
            return profilePath != null && string.Equals(profilePath, processPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private TrackedGame? TryTrack(int pid, IEnumerable<GameProfile> candidates)
    {
        if (!candidates.Any()) return null;
        Process? process = null;
        try
        {
            process = Process.GetProcessById(pid);
            if (HasExited(process)) return null;
            var path = TryNormalizePath(GetProcessExecutablePath(process));
            string processName = process.ProcessName;
            var profile = candidates
                .Where(c => string.Equals(ProcessName(c.ProcessName), processName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(c => string.IsNullOrEmpty(c.ExecutablePath))
                .FirstOrDefault(c => string.IsNullOrEmpty(c.ExecutablePath) || (path != null && string.Equals(TryNormalizePath(c.ExecutablePath), path, StringComparison.OrdinalIgnoreCase)));
            if (profile == null) return null;
            var result = new TrackedGame(profile, process, NewSession(profile));
            process = null;
            return result;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
        finally { process?.Dispose(); }
    }

    private static string? TryNormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim().Trim('"'))); }
        catch { return path; }
    }

    private static string ProcessName(string name) => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch (InvalidOperationException) { return true; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private static string? GetProcessExecutablePath(Process process)
    {
        try
        {
            int capacity = 2000;
            var builder = new StringBuilder(capacity);
            IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, process.Id);
            if (hProc != IntPtr.Zero)
            {
                try { if (NativeMethods.QueryFullProcessImageName(hProc, 0, builder, ref capacity)) return builder.ToString(); }
                finally { NativeMethods.CloseHandle(hProc); }
            }
            return process.MainModule?.FileName;
        }
        catch { return null; }
    }

    public void Dispose()
    {
        lock (_monitoringGate)
        {
            if (_disposed) return;
            _disposed = true;
            _isRunning = false;
            _scanTimer.Dispose();
            if (_scanning == 0) DisposeProcessesLocked();
        }
    }

    private void DisposeProcessesLocked()
    {
        foreach (var game in _trackedByProfile.Values)
            foreach (var proc in game.Processes.Values)
                proc.Dispose();
        _trackedGames.Clear();
        _trackedByProfile.Clear();
        while (_launchedGames.TryDequeue(out var launch)) launch.Process.Dispose();
        _activeGames = [];
    }
}
