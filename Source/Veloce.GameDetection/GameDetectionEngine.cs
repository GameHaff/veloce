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
                            _activeGameProcess = null;
                            _activeProcessId = 0;
                            _missingHeartbeats = 0;
                            GameExited?.Invoke(exitedProfile);
                        }
                    }
                    return;
                }

                // If no active game, scan running processes
                var processes = Process.GetProcesses();
                foreach (var proc in processes)
                {
                    try
                    {
                        string processName = proc.ProcessName;
                        var profile = _profileRepo.FindByProcessName(processName);
                        if (profile != null && !proc.HasExited)
                        {
                            _activeGameProfile = profile;
                            _activeGameProcess = proc;
                            _activeProcessId = proc.Id;
                            _missingHeartbeats = 0;

                            profile.LastPlayed = DateTime.Now;
                            _profileRepo.AddOrUpdateProfile(profile);

                            Logger.Info($"Game detected: '{profile.Name}' (Process: {processName}, PID: {proc.Id})", "GameDetection");
                            GameStarted?.Invoke(profile, proc);
                            break;
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"Game scan error: {ex.Message}", "GameDetection");
            }
        }

        public void Dispose()
        {
            Stop();
            _scanTimer?.Dispose();
        }
    }
}
