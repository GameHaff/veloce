using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
using Veloce.Native;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection
{
    public class GameDetectionEngine : IDisposable
    {
        private readonly GameProfileRepository _profileRepo;
        private readonly Timer _scanTimer;
        private readonly object _monitoringGate = new();
        private sealed record TrackedGame(GameProfile Profile, Process Process, GameSessionRecord Session);
        private readonly Dictionary<int, TrackedGame> _trackedGames = new();
        private readonly Queue<TrackedGame> _launchedGames = new();
        private volatile TrackedGame[] _activeGames = [];
        private int _scanning;
        private volatile bool _isRunning;
        private volatile bool _discoveryEnabled;
        private bool _disposed;
        private int _intervalMs = 1000;

        public GameProfile? ActiveGameProfile => _activeGames.FirstOrDefault()?.Profile;
        public Process? ActiveGameProcess => _activeGames.FirstOrDefault()?.Process;
        public string? ActiveSessionId => _activeGames.FirstOrDefault()?.Session.Id;
        public bool IsGameRunning => _activeGames.Length > 0;
        public bool IsMonitoring => _isRunning;

        public (GameProfile Profile, Process Process, string SessionId)? GetActiveTarget(string? sessionId = null) =>
            _activeGames.FirstOrDefault(game => sessionId == null || game.Session.Id == sessionId) is { } active
                ? (active.Profile, active.Process, active.Session.Id) : null;

        public (GameProfile Profile, string SessionId)[] GetActiveSessions() =>
            _activeGames.Select(game => (game.Profile, game.Session.Id)).ToArray();

        public event Action<GameProfile, Process, GameSessionRecord>? GameStarted;
        public event Action<GameProfile, GameSessionRecord>? GameExited;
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
                _intervalMs = Math.Max(1000, intervalMs);
                if (_discoveryEnabled) return;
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

        private void OnScanTick(object? state)
        {
            TrackedGame[] launches;
            lock (_monitoringGate)
            {
                if (!_isRunning || _disposed || _scanning != 0) return;
                _scanning = 1;
                launches = _launchedGames.ToArray();
                _launchedGames.Clear();
            }

            try
            {
                var exited = _trackedGames.Where(entry => HasExited(entry.Value.Process)).ToArray();
                foreach (var entry in exited)
                    _trackedGames.Remove(entry.Key);

                // Register arrivals before reporting departures so a process swap does not
                // release shared settings while another matching game is running.
                foreach (var launch in launches)
                {
                    if (_trackedGames.TryGetValue(launch.Process.Id, out var existing))
                    {
                        if (!ReferenceEquals(launch.Process, existing.Process)) launch.Process.Dispose();
                    }
                    else if (HasExited(launch.Process))
                        launch.Process.Dispose();
                    else
                        Register(launch);
                }

                if (_discoveryEnabled)
                {
                    var profiles = _profileRepo.GetAllProfiles()
                        .Where(profile => profile.IsEnabled && !string.IsNullOrWhiteSpace(profile.ProcessName))
                        .ToLookup(profile => ProcessName(profile.ProcessName), StringComparer.OrdinalIgnoreCase);
                    if (profiles.Count > 0) DiscoverRunningGames(profiles);
                }

                _activeGames = _trackedGames.Values.ToArray();
                foreach (var entry in exited)
                {
                    var game = entry.Value;
                    game.Process.Dispose();
                    Logger.Info($"Game process '{game.Profile.Name}' exited (PID: {entry.Key})", "GameDetection");
                    GameExited?.Invoke(game.Profile, new GameSessionRecord
                    {
                        Id = game.Session.Id, ProfileId = game.Profile.Id,
                        DetectedAt = game.Session.DetectedAt, EndedAt = DateTime.UtcNow
                    });
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Game scan error: {ex.Message}", "GameDetection");
            }
            finally
            {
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

        private void DiscoverRunningGames(ILookup<string, GameProfile> profiles)
        {
            using var processes = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
            var entry = new NativeMethods.PROCESSENTRY32 { Size = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32>() };
            if (processes.IsInvalid || !NativeMethods.Process32First(processes, ref entry)) return;
            do
            {
                if (!_discoveryEnabled) break;
                if (_trackedGames.ContainsKey(entry.ProcessId)) continue;
                var candidates = profiles[ProcessName(entry.ExecutableName ?? string.Empty)];
                var tracked = TryTrack(entry.ProcessId, candidates);
                if (tracked != null) Register(tracked);
            } while (NativeMethods.Process32Next(processes, ref entry));
        }

        private void Register(TrackedGame tracked)
        {
            _trackedGames.Add(tracked.Process.Id, tracked);
            _activeGames = _trackedGames.Values.ToArray();
            tracked.Profile.LastPlayed = DateTime.Now;
            try { _profileRepo.RecordPlayed(tracked.Profile.Id, tracked.Profile.LastPlayed); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warning($"Could not update game history: {ex.Message}", "GameDetection");
            }
            Logger.Info($"Game detected: '{tracked.Profile.Name}' (PID: {tracked.Process.Id})", "GameDetection");
            GameStarted?.Invoke(tracked.Profile, tracked.Process, tracked.Session);
        }

        private static GameSessionRecord NewSession(GameProfile profile) =>
            new() { ProfileId = profile.Id, DetectedAt = DateTime.UtcNow };

        private static bool MatchesExecutable(GameProfile profile, Process process)
        {
            try
            {
                if (process.HasExited) return false;
                string? profilePath = TryNormalizePath(profile.ExecutablePath);
                string? processPath = TryNormalizePath(GetProcessExecutablePath(process));
                return profilePath != null && string.Equals(profilePath, processPath, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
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
                    .Where(candidate => string.Equals(ProcessName(candidate.ProcessName), processName, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(candidate => string.IsNullOrEmpty(candidate.ExecutablePath))
                    .FirstOrDefault(candidate => string.IsNullOrEmpty(candidate.ExecutablePath) ||
                        (path != null && string.Equals(TryNormalizePath(candidate.ExecutablePath), path, StringComparison.OrdinalIgnoreCase)));
                if (profile == null) return null;
                var result = new TrackedGame(profile, process, NewSession(profile));
                process = null;
                return result;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return null;
            }
            finally { process?.Dispose(); }
        }

        private static string? TryNormalizePath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim().Trim('"'))); }
            catch { return path; }
        }

        private static string ProcessName(string name) =>
            name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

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
                // Requires PROCESS_QUERY_LIMITED_INFORMATION
                int capacity = 2000;
                var builder = new System.Text.StringBuilder(capacity);
                IntPtr hProc = Veloce.Native.NativeMethods.OpenProcess(Veloce.Native.NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, process.Id);
                if (hProc != IntPtr.Zero)
                {
                    try
                    {
                        if (Veloce.Native.NativeMethods.QueryFullProcessImageName(hProc, 0, builder, ref capacity))
                        {
                            return builder.ToString();
                        }
                    }
                    finally
                    {
                        Veloce.Native.NativeMethods.CloseHandle(hProc);
                    }
                }
                return process.MainModule?.FileName; // Fallback
            }
            catch
            {
                return null;
            }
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
            foreach (var game in _trackedGames.Values) game.Process.Dispose();
            _trackedGames.Clear();
            while (_launchedGames.TryDequeue(out var launch)) launch.Process.Dispose();
            _activeGames = [];
        }
    }
}
