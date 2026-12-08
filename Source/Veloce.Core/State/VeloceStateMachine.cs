using System;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.Core.State;

public class VeloceStateMachine
{
    private readonly object _stateLock = new();
    private OptimizationState _currentState = OptimizationState.Idle;
    private string _activeGameName = string.Empty, _statusDescription = "SYSTEM READY";

    public OptimizationState CurrentState { get { lock (_stateLock) return _currentState; } }
    public string ActiveGameName { get { lock (_stateLock) return _activeGameName; } }
    public string StatusDescription { get { lock (_stateLock) return _statusDescription; } }
    public event Action<OptimizationState, OptimizationState, string>? StateChanged;

    public bool TransitionTo(OptimizationState nextState, string gameName = "", string description = "")
    {
        OptimizationState previousState;
        string statusDesc;
        lock (_stateLock)
        {
            if (!IsValidTransition(_currentState, nextState))
            { Logger.Warning($"Invalid state transition attempted: {_currentState} -> {nextState}", "StateMachine"); return false; }
            previousState = _currentState;
            _currentState = nextState;
            if (!string.IsNullOrEmpty(gameName)) _activeGameName = gameName;
            else if (nextState == OptimizationState.Idle) _activeGameName = string.Empty;
            statusDesc = _statusDescription = string.IsNullOrEmpty(description) ? GetDefaultDescription(nextState, _activeGameName) : description;
        }
        Logger.Info($"State transition: {previousState} -> {nextState} [{statusDesc}]", "StateMachine");
        StateChanged?.Invoke(previousState, nextState, statusDesc);
        return true;
    }

    private static bool IsValidTransition(OptimizationState from, OptimizationState to) =>
        from == to || to is OptimizationState.Error or OptimizationState.RecoveryRequired || (from, to) switch
        {
            (OptimizationState.Idle, OptimizationState.Restoring or OptimizationState.Detecting or OptimizationState.Snapshotting or OptimizationState.Boosting) => true,
            (OptimizationState.Detecting, OptimizationState.Snapshotting or OptimizationState.Idle) => true,
            (OptimizationState.Snapshotting, OptimizationState.Boosting or OptimizationState.Idle) => true,
            (OptimizationState.Boosting, OptimizationState.Idle or OptimizationState.BoostActive or OptimizationState.Restoring) => true,
            (OptimizationState.BoostActive, OptimizationState.Restoring or OptimizationState.Snapshotting) => true,
            (OptimizationState.Restoring, OptimizationState.Restored or OptimizationState.Idle or OptimizationState.BoostActive) => true,
            (OptimizationState.Restored, OptimizationState.Idle) => true,
            (OptimizationState.Error or OptimizationState.RecoveryRequired, OptimizationState.Idle or OptimizationState.Restoring) => true,
            _ => false
        };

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
