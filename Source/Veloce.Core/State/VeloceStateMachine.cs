using System;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.Core.State
{
    public class VeloceStateMachine
    {
        private readonly object _stateLock = new();
        private OptimizationState _currentState = OptimizationState.Idle;
        private string _activeGameName = string.Empty;
        private string _statusDescription = "SYSTEM READY";

        public OptimizationState CurrentState
        {
            get { lock (_stateLock) return _currentState; }
        }

        public string ActiveGameName
        {
            get { lock (_stateLock) return _activeGameName; }
        }

        public string StatusDescription
        {
            get { lock (_stateLock) return _statusDescription; }
        }

        public event Action<OptimizationState, OptimizationState, string>? StateChanged;

        public bool TransitionTo(OptimizationState nextState, string gameName = "", string description = "")
        {
            OptimizationState previousState;
            lock (_stateLock)
            {
                if (!IsValidTransition(_currentState, nextState))
                {
                    Logger.Warning($"Invalid state transition attempted: {_currentState} -> {nextState}", "StateMachine");
                    return false;
                }

                previousState = _currentState;
                _currentState = nextState;
                if (!string.IsNullOrEmpty(gameName))
                {
                    _activeGameName = gameName;
                }
                else if (nextState == OptimizationState.Idle)
                {
                    _activeGameName = string.Empty;
                }

                _statusDescription = string.IsNullOrEmpty(description) ? GetDefaultDescription(nextState, _activeGameName) : description;
            }

            Logger.Info($"State transition: {previousState} -> {nextState} [{_statusDescription}]", "StateMachine");
            StateChanged?.Invoke(previousState, nextState, _statusDescription);
            return true;
        }

        private static bool IsValidTransition(OptimizationState from, OptimizationState to)
        {
            if (from == to) return true;
            if (to == OptimizationState.Error || to == OptimizationState.RecoveryRequired) return true;

            return (from, to) switch
            {
                (OptimizationState.Idle, OptimizationState.Detecting) => true,
                (OptimizationState.Idle, OptimizationState.Snapshotting) => true,
                (OptimizationState.Idle, OptimizationState.Boosting) => true,
                (OptimizationState.Idle, OptimizationState.Restoring) => true,
                (OptimizationState.Detecting, OptimizationState.Snapshotting) => true,
                (OptimizationState.Detecting, OptimizationState.Idle) => true,
                (OptimizationState.Snapshotting, OptimizationState.Boosting) => true,
                (OptimizationState.Snapshotting, OptimizationState.Idle) => true,
                (OptimizationState.Boosting, OptimizationState.BoostActive) => true,
                (OptimizationState.Boosting, OptimizationState.Restoring) => true,
                (OptimizationState.BoostActive, OptimizationState.Restoring) => true,
                (OptimizationState.Restoring, OptimizationState.Restored) => true,
                (OptimizationState.Restoring, OptimizationState.Idle) => true,
                (OptimizationState.Restored, OptimizationState.Idle) => true,
                (OptimizationState.Error, OptimizationState.Idle) => true,
                (OptimizationState.Error, OptimizationState.Restoring) => true,
                (OptimizationState.Error, OptimizationState.Snapshotting) => true,
                (OptimizationState.Restored, OptimizationState.Snapshotting) => true,
                (OptimizationState.RecoveryRequired, OptimizationState.Snapshotting) => true,
                (OptimizationState.RecoveryRequired, OptimizationState.Restoring) => true,
                (OptimizationState.RecoveryRequired, OptimizationState.Idle) => true,
                _ => false 
            };
        }

        private static string GetDefaultDescription(OptimizationState state, string game) => state switch
        {
            OptimizationState.Idle => "SYSTEM READY",
            OptimizationState.Detecting => $"Game detected: {game}",
            OptimizationState.Snapshotting => "Creating system snapshot...",
            OptimizationState.Boosting => "Applying gaming optimizations...",
            OptimizationState.BoostActive => $"BOOST ACTIVE ({game})",
            OptimizationState.Restoring => "Restoring baseline system state...",
            OptimizationState.Restored => "System restored to normal",
            OptimizationState.Error => "Partial optimization failure",
            OptimizationState.RecoveryRequired => "Recovery required for unclosed session",
            _ => "UNKNOWN"
        };
    }
}
