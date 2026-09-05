using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Models;
using Veloce.Optimization;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    public ObservableCollection<SnapshotStatusViewModel> SnapshotDetails { get; } = new();
    private string _recoveryStatusMessage = "";
    public string RecoveryStatusMessage { get => _recoveryStatusMessage; private set => SetProperty(ref _recoveryStatusMessage, value); }

    public void CheckRecoveryAtStartup()
    {
        RefreshRecoveryStatus();
        if (HasUnfinishedSessions)
            _stateMachine.TransitionTo(Snapshots.Any(s => s.RecoveryRequired)
                ? OptimizationState.RecoveryRequired : OptimizationState.Error);
    }

    private void RefreshRecoveryStatus()
    {
        ReloadSnapshots();
        HasUnfinishedSessions = Snapshots.Any(s => s.RecoveryRequired || s.PersistenceFailed);
        RecoveryStatusMessage = HasUnfinishedSessions
            ? $"확인이 필요한 세션 {Snapshots.Count(s => s.RecoveryRequired || s.PersistenceFailed)}개 · 스냅샷에서 원인과 저장 상태를 확인하세요."
            : "";
    }

    public Task HandleGameStartedAsync(GameProfile profile, Process? process = null)
    {
        if (!Config.EnableAutoBoost || App.IsSafeMode) return Task.CompletedTask;
        return ExecuteProfileTransactionAsync(profile, process);
    }

    public Task HandleGameExitedAsync(GameProfile profile)
    {
        if (!Config.EnableAutoRestore || App.IsSafeMode) return Task.CompletedTask;
        return RestoreSessionsAsync(() => _snapshotEngine!.GetAllSnapshots().Where(s =>
            s.GameName == profile.Name && s.ProcessName == profile.ProcessName &&
            (s.IsActive || s.RecoveryRequired || s.PersistenceFailed)));
    }

    private async Task ExecuteProfileTransactionAsync(GameProfile? profile, Process? process = null, IOptimizer? single = null)
    {
        if (profile == null || _boostEngine == null || _snapshotEngine == null) return;
        await _lifecycleGate.WaitAsync();
        IsBusy = true;
        try
        {
            RefreshRecoveryStatus();
            if (HasUnfinishedSessions)
            {
                _stateMachine.TransitionTo(Snapshots.Any(s => s.RecoveryRequired)
                    ? OptimizationState.RecoveryRequired : OptimizationState.Error);
                ShowError("최적화 보류", "이전 세션 확인 필요", RecoveryStatusMessage);
                return;
            }
            if (!_stateMachine.TransitionTo(OptimizationState.Snapshotting, profile.Name) ||
                !_stateMachine.TransitionTo(OptimizationState.Boosting, profile.Name)) return;
            var summary = single == null
                ? await _boostEngine.BoostAsync(profile.Name, profile.ProcessName, profile.ProfileType, process)
                : await _boostEngine.ExecuteSingleAsync(single, profile.ProfileType, process);
            RunOnUI(() =>
            {
                lock (_boostResultsLock)
                {
                    LastBoostResults.Clear();
                    foreach (var result in summary.Results) LastBoostResults.Add(result);
                }
            });
            RefreshRecoveryStatus();
            if (summary.IsSuccessful && !HasUnfinishedSessions)
            {
                HasErrorMessage = false;
                _stateMachine.TransitionTo(OptimizationState.BoostActive, profile.Name);
                AddLog($"[Boost] {profile.Name}: 최적화 완료");
            }
            else
            {
                _stateMachine.TransitionTo(summary.Snapshot?.RecoveryRequired == true
                    ? OptimizationState.RecoveryRequired : OptimizationState.Error, profile.Name);
                ShowError("최적화 실패", "최적화가 완료되지 않았습니다", summary.PersistenceFailed
                    ? "스냅샷 저장 실패가 발생했습니다. 시스템 복원 결과와 디스크 기록을 확인하세요."
                    : "적용 또는 복원 실패가 발생했습니다. 스냅샷의 원인과 항목을 확인하세요.");
            }
        }
        catch (Exception ex)
        {
            _stateMachine.TransitionTo(OptimizationState.Error, profile.Name);
            ShowError("최적화 오류", "작업을 완료하지 못했습니다", ex.Message);
        }
        finally { IsBusy = false; _lifecycleGate.Release(); }
    }

    private async Task RestoreSessionsAsync(Func<IEnumerable<SnapshotRecord>> select)
    {
        if (_snapshotEngine == null || _boostEngine == null || _recoveryEngine == null) return;
        await _lifecycleGate.WaitAsync();
        IsBusy = true;
        try
        {
            var sessions = select().OrderByDescending(s => s.CreatedAt).ToList();
            if (sessions.Count == 0) { RefreshRecoveryStatus(); return; }
            if (!_stateMachine.TransitionTo(OptimizationState.Restoring)) return;
            bool success = true;
            foreach (var snapshot in sessions)
            {
                // Restore the entire session: a single optimizer must not mark unrelated items restored.
                if (!await _boostEngine.RestoreSnapshotAsync(snapshot)) success = false;
            }
            RefreshRecoveryStatus();
            if (success && !HasUnfinishedSessions)
            {
                HasErrorMessage = false;
                var active = Snapshots.FirstOrDefault(s => s.IsActive && !s.IsRestored);
                if (active != null) _stateMachine.TransitionTo(OptimizationState.BoostActive, active.GameName);
                else
                {
                    _stateMachine.TransitionTo(OptimizationState.Restored);
                    _stateMachine.TransitionTo(OptimizationState.Idle);
                }
                AddLog("[Restore] 시스템 복원과 상태 저장이 완료되었습니다.");
            }
            else
            {
                _stateMachine.TransitionTo(Snapshots.Any(s => s.RecoveryRequired)
                    ? OptimizationState.RecoveryRequired : OptimizationState.Error);
                ShowError("복원 미완료", "복원 결과 확인 필요", "스냅샷에서 복원 실패 원인과 저장 실패 여부를 확인하세요.");
            }
        }
        catch (Exception ex)
        {
            _stateMachine.TransitionTo(OptimizationState.Error);
            ShowError("복원 오류", "복원을 완료하지 못했습니다", ex.Message);
        }
        finally { IsBusy = false; _lifecycleGate.Release(); }
    }
}
