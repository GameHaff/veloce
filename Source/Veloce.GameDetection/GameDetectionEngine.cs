using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection
{
    public class GameDetectionEngine : IDisposable
    {
        private readonly GameProfileRepository _profileRepo;
        private readonly Timer _scanTimer;
        private GameProfile? _activeGameProfile;
        private Process? _activeGameProcess;
        private int _activeProcessId = 0;
        private GameSessionRecord? _activeSession;
        private int _scanning;
        private int _missingHeartbeats = 0;
        private bool _isRunning = false;
        private const int MissingHeartbeatThreshold = 2;

        public GameProfile? ActiveGameProfile => _activeGameProfile;
        public Process? ActiveGameProcess => _activeGameProcess;
        public bool IsGameRunning => _activeGameProfile != null && _activeGameProcess != null && !_activeGameProcess.HasExited;
        public bool IsMonitoring => _isRunning;

        public event Action<GameProfile, Process, GameSessionRecord>? GameStarted;
        public event Action<GameProfile, GameSessionRecord>? GameExited;

        public GameDetectionEngine(GameProfileRepository profileRepo)
        {
            _profileRepo = profileRepo;
            _scanTimer = new Timer(OnScanTick, null, Timeout.Infinite, Timeout.Infinite);
        }

        public void Start(int intervalMs = 1500)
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
                // Check if active process is still alive
                if (_activeGameProcess != null)
                {
                    bool isStillRunning = false;
                    try
                    {
                        if (!_activeGameProcess.HasExited)
                        {
                            isStillRunning = true;
                            _missingHeartbeats = 0;
                        }
                    }
                    catch
                    {
                        isStillRunning = false;
                    }

                    if (!isStillRunning)
                    {
                        _missingHeartbeats++;
                        if (_missingHeartbeats >= MissingHeartbeatThreshold)
                        {
                            var exitedProfile = _activeGameProfile!;
                            Logger.Info($"Game process '{exitedProfile.Name}' exited (PID: {_activeProcessId})", "GameDetection");
                            _activeGameProfile = null;
                            _activeGameProcess?.Dispose();
                            _activeGameProcess = null;
                            _activeProcessId = 0;
                            _missingHeartbeats = 0;
                            var session = _activeSession!;
                            _activeSession = null;
                            GameExited?.Invoke(exitedProfile, new GameSessionRecord
                            {
                                Id = session.Id, ProfileId = session.ProfileId,
                                DetectedAt = session.DetectedAt, EndedAt = DateTime.UtcNow
                            });
                        }
                    }
                    return;
                }

                // If no active game, scan running processes
                // Only scan processes that match our known Game Profiles to minimize overhead
                var knownProfiles = _profileRepo.GetAllProfiles()
                    .Where(profile => profile.IsEnabled && !string.IsNullOrWhiteSpace(profile.ProcessName))
                    .ToLookup(profile => profile.ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        ? profile.ProcessName[..^4] : profile.ProcessName,
                        StringComparer.OrdinalIgnoreCase);
                if (knownProfiles.Count == 0) return;

                var processes = Process.GetProcesses();
                try
                {
                    foreach (var proc in processes)
                    {
                        try
                        {
                            string processName = proc.ProcessName;
                            if (!knownProfiles.Contains(processName) || proc.HasExited) continue;

                            string? exePath = GetProcessExecutablePath(proc);
                            var candidates = knownProfiles[processName];
                            var profile = candidates.FirstOrDefault(candidate =>
                                    string.Equals(candidate.ExecutablePath, exePath, StringComparison.OrdinalIgnoreCase) &&
                                    !string.IsNullOrEmpty(candidate.ExecutablePath))
                                ?? candidates.FirstOrDefault(candidate => string.IsNullOrEmpty(candidate.ExecutablePath));
                            if (profile != null)
                            {

                                DateTime? startTime = null;
                                try { startTime = proc.StartTime; } catch { }

                                _activeGameProfile = profile;
                                _activeGameProcess = proc;
                                _activeProcessId = proc.Id;
                                _missingHeartbeats = 0;

                                _activeSession = new GameSessionRecord { ProfileId = profile.Id, DetectedAt = DateTime.UtcNow };
                                profile.LastPlayed = DateTime.Now;
                                _profileRepo.AddOrUpdateProfile(profile);

                                string startStr = startTime.HasValue ? startTime.Value.ToString("O") : "Unknown";
                                Logger.Info($"Game detected: '{profile.Name}' (Process: {processName}, PID: {proc.Id}, Path: {exePath ?? "Unknown"}, StartTime: {startStr})", "GameDetection");
                                GameStarted?.Invoke(profile, proc, _activeSession);
                                break;
                            }
                        }
                        catch { } // Ignore access denied on individual processes
                    }
                }
                finally
                {
                    foreach (var proc in processes)
                    {
                        if (_activeGameProcess != proc)
                        {
                            proc.Dispose();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Game scan error: {ex.Message}", "GameDetection");
            }
            finally { Volatile.Write(ref _scanning, 0); }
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
            _activeGameProcess?.Dispose();
        }
    }
}
