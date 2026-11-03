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
        private int _missingHeartbeats = 0;
        private bool _isRunning = false;
        private int _scanInProgress = 0;
        private const int MissingHeartbeatThreshold = 2;

        public GameProfile? ActiveGameProfile => _activeGameProfile;
        public Process? ActiveGameProcess => _activeGameProcess;
        public bool IsMonitoring => _isRunning;

        public event Action<GameProfile, Process>? GameStarted;
        public event Action<GameProfile>? GameExited;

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
            if (!_isRunning) return;
            // System.Threading.Timer callbacks can overlap when a scan takes longer than the interval.
            if (Interlocked.Exchange(ref _scanInProgress, 1) == 1) return;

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
                        // HasExited can throw for protected processes; fall back to a PID lookup.
                        isStillRunning = IsProcessAlive(_activeProcessId, _activeGameProfile?.ProcessName);
                        if (isStillRunning) _missingHeartbeats = 0;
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
                            GameExited?.Invoke(exitedProfile);
                        }
                    }
                    return;
                }

                // If no active game, scan running processes
                // Only scan processes that match our known Game Profiles to minimize overhead
                var knownNames = _profileRepo.GetAllProfiles()
                    .Where(p => p.IsEnabled && !string.IsNullOrWhiteSpace(p.ProcessName))
                    .Select(p => p.ProcessName.ToLowerInvariant())
                    .ToHashSet();
                if (knownNames.Count == 0) return;
                
                var processes = Process.GetProcesses();
                try
                {
                    foreach (var proc in processes)
                    {
                        try
                        {
                            bool exited;
                            try { exited = proc.HasExited; } catch { exited = false; }
                            if (exited) continue;

                            string processName = proc.ProcessName;
                            if (!knownNames.Contains(processName.ToLowerInvariant())) continue;

                            var profile = _profileRepo.FindByProcessName(processName);
                            if (profile != null && profile.IsEnabled)
                            {
                                // Verify the executable location when possible (prevents unrelated processes
                                // that merely share a name from triggering a boost).
                                string? exePath = GetProcessExecutablePath(proc);
                                if (!IsExecutableMatch(profile, exePath))
                                {
                                    continue;
                                }

                                DateTime? startTime = null;
                                try { startTime = proc.StartTime; } catch { }

                                _activeGameProfile = profile;
                                _activeGameProcess = proc;
                                _activeProcessId = proc.Id;
                                _missingHeartbeats = 0;

                                profile.LastPlayed = DateTime.Now;
                                _profileRepo.AddOrUpdateProfile(profile);

                                string startStr = startTime.HasValue ? startTime.Value.ToString("O") : "Unknown";
                                Logger.Info($"Game detected: '{profile.Name}' (Process: {processName}, PID: {proc.Id}, Path: {exePath ?? "Unknown"}, StartTime: {startStr})", "GameDetection");
                                GameStarted?.Invoke(profile, proc);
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
            finally
            {
                Interlocked.Exchange(ref _scanInProgress, 0);
            }
        }

        /// <summary>
        /// Decides whether a running executable belongs to the given profile. The path check is only enforced
        /// when both sides are known: protected/elevated games often deny path queries, and profiles may point
        /// at a launcher stub whose real game binary lives in a sub folder of the same installation.
        /// </summary>
        public static bool IsExecutableMatch(GameProfile profile, string? runningExePath)
        {
            if (string.IsNullOrWhiteSpace(runningExePath)) return true;
            if (string.IsNullOrWhiteSpace(profile.ExecutablePath) || !File.Exists(profile.ExecutablePath)) return true;

            if (string.Equals(NormalizePath(profile.ExecutablePath), NormalizePath(runningExePath), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string runningFull = NormalizePath(runningExePath);
            foreach (var root in new[] { profile.InstallationDirectory, Path.GetDirectoryName(profile.ExecutablePath) })
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                string rootFull = NormalizePath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (runningFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        private static bool IsProcessAlive(int pid, string? expectedName)
        {
            if (pid <= 0) return false;
            try
            {
                using var p = Process.GetProcessById(pid);
                return expectedName == null || p.ProcessName.Equals(expectedName, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static string NormalizePath(string path)
        {
            try { return Path.GetFullPath(path); } catch { return path; }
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
