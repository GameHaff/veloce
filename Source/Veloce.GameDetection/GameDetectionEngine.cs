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
        private sealed record TrackedGame(GameProfile Profile, Process Process, GameSessionRecord Session);
        private readonly Dictionary<int, TrackedGame> _trackedGames = new();
        private volatile TrackedGame[] _activeGames = [];
        private int _scanning;
        private volatile bool _isRunning;

        public GameProfile? ActiveGameProfile => _activeGames.FirstOrDefault()?.Profile;
        public Process? ActiveGameProcess => _activeGames.FirstOrDefault()?.Process;
        public string? ActiveSessionId => _activeGames.FirstOrDefault()?.Session.Id;
        public bool IsGameRunning => _activeGames.Length > 0;
        public bool IsMonitoring => _isRunning;

        public event Action<GameProfile, Process, GameSessionRecord>? GameStarted;
        public event Action<GameProfile, GameSessionRecord>? GameExited;

        public GameDetectionEngine(GameProfileRepository profileRepo)
        {
            _profileRepo = profileRepo;
            _scanTimer = new Timer(OnScanTick, null, Timeout.Infinite, Timeout.Infinite);
        }

        public void Start(int intervalMs = 1000)
        {
            if (_isRunning) return;
            _isRunning = true;
            _scanTimer.Change(500, Math.Max(1000, intervalMs));
            Logger.Info("Game detection engine started", "GameDetection");
        }

        public void Stop()
        {
            if (!_isRunning) return;
            _isRunning = false;
            _scanTimer.Change(Timeout.Infinite, Timeout.Infinite);
            Logger.Info("Game detection engine stopped", "GameDetection");
        }

        private void OnScanTick(object? state)
        {
            if (!_isRunning || Interlocked.Exchange(ref _scanning, 1) != 0) return;

            try
            {
                var profiles = _profileRepo.GetAllProfiles()
                    .Where(profile => profile.IsEnabled && !string.IsNullOrWhiteSpace(profile.ProcessName))
                    .ToLookup(profile => ProcessName(profile.ProcessName), StringComparer.OrdinalIgnoreCase);
                var exited = _trackedGames.Where(entry => HasExited(entry.Value.Process)).ToArray();
                foreach (var entry in exited)
                    _trackedGames.Remove(entry.Key);

                // Register arrivals before reporting departures so a process swap does not
                // release shared settings while another matching game is running.
                if (profiles.Count > 0)
                {
                    using var processes = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
                    var entry = new NativeMethods.PROCESSENTRY32
                    {
                        Size = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32>()
                    };
                    if (!processes.IsInvalid && NativeMethods.Process32First(processes, ref entry))
                    {
                        do
                        {
                            if (_trackedGames.ContainsKey(entry.ProcessId)) continue;
                            var candidates = profiles[ProcessName(entry.ExecutableName ?? string.Empty)];
                            var tracked = TryTrack(entry.ProcessId, candidates);
                            if (tracked == null) continue;
                            _trackedGames.Add(entry.ProcessId, tracked);
                            _activeGames = _trackedGames.Values.ToArray();
                            GameStarted?.Invoke(tracked.Profile, tracked.Process, tracked.Session);
                        } while (NativeMethods.Process32Next(processes, ref entry));
                    }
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
            finally { Volatile.Write(ref _scanning, 0); }
        }

        private TrackedGame? TryTrack(int pid, IEnumerable<GameProfile> candidates)
        {
            if (!candidates.Any()) return null;
            Process? process = null;
            try
            {
                process = Process.GetProcessById(pid);
                if (process.HasExited) return null;
                var path = GetProcessExecutablePath(process);
                string processName = process.ProcessName;
                var profile = candidates
                    .Where(candidate => string.Equals(ProcessName(candidate.ProcessName), processName, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(candidate => string.IsNullOrEmpty(candidate.ExecutablePath))
                    .FirstOrDefault(candidate => string.IsNullOrEmpty(candidate.ExecutablePath) ||
                        string.Equals(candidate.ExecutablePath, path, StringComparison.OrdinalIgnoreCase));
                if (profile == null) return null;
                profile.LastPlayed = DateTime.Now;
                try { _profileRepo.AddOrUpdateProfile(profile); }
                catch (IOException ex) { Logger.Warning($"Could not update game history: {ex.Message}", "GameDetection"); }
                Logger.Info($"Game detected: '{profile.Name}' (Process: {processName}, PID: {pid})", "GameDetection");
                var result = new TrackedGame(profile, process,
                    new GameSessionRecord { ProfileId = profile.Id, DetectedAt = DateTime.UtcNow });
                process = null;
                return result;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return null;
            }
            finally { process?.Dispose(); }
        }

        private static string ProcessName(string name) =>
            name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

        private static bool HasExited(Process process)
        {
            try { return process.HasExited; }
            catch (InvalidOperationException) { return true; }
        }

        private string? GetProcessExecutablePath(Process process)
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
            Stop();
            _scanTimer?.Dispose();
            foreach (var game in _activeGames) game.Process.Dispose();
        }
    }
}
