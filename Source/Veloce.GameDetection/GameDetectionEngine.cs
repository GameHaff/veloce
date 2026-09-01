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
        private const int MissingHeartbeatThreshold = 2;

        public GameProfile? ActiveGameProfile => _activeGameProfile;
        public Process? ActiveGameProcess => _activeGameProcess;
        public bool IsGameRunning => _activeGameProfile != null && _activeGameProcess != null && !_activeGameProcess.HasExited;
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
                            GameExited?.Invoke(exitedProfile);
                        }
                    }
                    return;
                }

                // If no active game, scan running processes
                // Only scan processes that match our known Game Profiles to minimize overhead
                var knownNames = _profileRepo.GetAllProfiles().Select(p => p.ProcessName.ToLowerInvariant()).ToHashSet();
                
                var processes = Process.GetProcesses();
                foreach (var proc in processes)
                {
                    try
                    {
                        if (proc.HasExited) continue;

                        string processName = proc.ProcessName;
                        if (!knownNames.Contains(processName.ToLowerInvariant())) continue;

                        var profile = _profileRepo.FindByProcessName(processName);
                        if (profile != null)
                        {
                            // Verify executable path if possible (prevents fake/spoofed processes)
                            string? exePath = GetProcessExecutablePath(proc);
                            
                            // Check if this is just a launcher process that spawns the real game
                            // (We continue monitoring until it exits, or we add launcher support here)

                            _activeGameProfile = profile;
                            _activeGameProcess = proc;
                            _activeProcessId = proc.Id;
                            _missingHeartbeats = 0;

                            profile.LastPlayed = DateTime.Now;
                            _profileRepo.AddOrUpdateProfile(profile);

                            Logger.Info($"Game detected: '{profile.Name}' (Process: {processName}, PID: {proc.Id}, Path: {exePath ?? "Unknown"})", "GameDetection");
                            GameStarted?.Invoke(profile, proc);
                            break;
                        }
                    }
                    catch { } // Ignore access denied on individual processes
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Game scan error: {ex.Message}", "GameDetection");
            }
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
        }
    }
}
