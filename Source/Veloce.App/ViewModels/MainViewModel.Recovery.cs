using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using Veloce.Core.Configuration;
using Veloce.Core.Models;
using Veloce.Core.Recovery;
using Veloce.Core.Storage;
using Veloce.Management;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    private readonly object _recoveryLock = new();
    private string _snapshotActiveSubTab = "Raw";

    public ObservableCollection<ChangeHistoryEntry> ChangeHistoryEntries { get; } = [];
    public ObservableCollection<LegacyBackupEntry> LegacyBackupEntries { get; } = [];
    public bool IsShowingRawSnapshots => IsShowingSnapshotList && _snapshotActiveSubTab == "Raw";
    public bool IsShowingSessionHistory => IsShowingSnapshotList && _snapshotActiveSubTab == "History";
    public bool IsShowingChangeLedger => IsShowingSnapshotList && _snapshotActiveSubTab == "Ledger";
    public bool IsShowingLegacyBackups => IsShowingSnapshotList && _snapshotActiveSubTab == "Legacy";
    public bool IsChangeLedgerEmpty => ChangeHistoryEntries.Count == 0;
    public bool IsLegacyBackupsEmpty => LegacyBackupEntries.Count == 0;

    public string? RestorePointBannerMessage { get; set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(HasRestorePointBanner)); } }
    public bool HasRestorePointBanner => !string.IsNullOrWhiteSpace(RestorePointBannerMessage);
    public string? CorruptSnapshotStatusMessage { get; set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(HasCorruptSnapshotStatusMessage)); } }
    public bool HasCorruptSnapshotStatusMessage => !string.IsNullOrWhiteSpace(CorruptSnapshotStatusMessage);
    public bool HasUnreadableSnapshots => _snapshotEngine?.HasUnreadableSnapshots == true;
    public string? PresetStatusMessage { get; set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(HasPresetStatusMessage)); } }
    public bool HasPresetStatusMessage => !string.IsNullOrWhiteSpace(PresetStatusMessage);

    public ObservableCollection<DebloatHistoryRecord> DebloatHistory => DebloatVM.DebloatHistory;
    public bool IsShowingDebloatHistory => DebloatVM.IsShowingDebloatHistory;
    public bool IsShowingDebloatPackages => DebloatVM.IsShowingDebloatPackages;
    public bool IsDebloatHistoryEmpty => DebloatVM.IsDebloatHistoryEmpty;

    public ICommand ShowChangeLedgerCommand => field ??= new RelayCommand(_ => SwitchRecoverySubTab("Ledger"));
    public ICommand ShowLegacyBackupsCommand => field ??= new RelayCommand(_ => SwitchRecoverySubTab("Legacy"));
    public ICommand CreateManualRestorePointCommand => field ??= new RelayCommand(async _ => await CreateManualRestorePointAsync());
    public ICommand QuarantineCorruptSnapshotsCommand => field ??= new RelayCommand(_ => QuarantineCorruptSnapshots());
    public ICommand RestoreLegacyBackupCommand => field ??= new RelayCommand<LegacyBackupEntry>(async e => await RestoreLegacyBackupAsync(e));
    public ICommand DeleteLegacyBackupCommand => field ??= new RelayCommand<LegacyBackupEntry>(DeleteLegacyBackup);
    public ICommand RestoreServiceCommand => field ??= new RelayCommand<WindowsServiceItem>(async s => await RestoreServiceWithConflictCheckAsync(s));
    public ICommand ReRegisterDebloatCommand => field ??= new RelayCommand<DebloatHistoryRecord>(async r => await ReRegisterDebloatHistoryAsync(r));
    public ICommand OpenDebloatStoreCommand => field ??= new RelayCommand<DebloatHistoryRecord>(r => { if (r != null) DebloatVM.OpenStoreRecoveryPage(r); });
    public ICommand RemoveUnclassifiedDebloatFromDrawerCommand => field ??= new RelayCommand(async _ => await RemoveUnclassifiedFromDrawerAsync(),
        _ => SelectedDrawerItem is { CanUnclassifiedAppRemove: true, UnclassifiedRemoveConsent: true, SourceModel: AppxPackageItem });
    public ICommand ExportPresetCommand => field ??= new RelayCommand(_ => ExportSettingsPreset());
    public ICommand ImportPresetCommand => field ??= new RelayCommand(_ => ImportSettingsPreset());

    private void SwitchRecoverySubTab(string tab) { _snapshotActiveSubTab = tab; _sessionHistorySelected = false; ReloadRecoveryLedgers(); RefreshSessionHistory(); }
    private LegacyBackupService CreateLegacyBackupService() => new(_snapshotEngine!, VeloceDataPaths.SnapshotsDirectory, VeloceDataPaths.QuarantineDirectory);

    public void QuarantineCorruptSnapshots()
    {
        if (_snapshotEngine == null) return;
        int moved = _snapshotEngine.QuarantineUnreadableSnapshots();
        CorruptSnapshotStatusMessage = string.Format(Loc["Snapshots_QuarantinedMsg"], moved);
        ReloadSnapshots();
        ReloadRecoveryLedgers();
        HasUnfinishedSessions = ReadSnapshots().Any(s => s.RecoveryRequired || (!s.IsPersistent && s.IsActive)) || _snapshotEngine.HasUnreadableSnapshots;
        if (!HasUnfinishedSessions && _stateMachine.CurrentState == OptimizationState.RecoveryRequired)
            _stateMachine.TransitionTo(OptimizationState.Idle);
        OnPropertyChanged(nameof(HasUnreadableSnapshots));
        AddLog($"[Snapshot Quarantine] {CorruptSnapshotStatusMessage}");
    }

    internal void ReloadRecoveryLedgers()
    {
        var history = _snapshotEngine != null ? new ChangeHistoryService(_snapshotEngine).GetUnifiedHistory() : [];
        var legacy = _snapshotEngine != null ? CreateLegacyBackupService().GetLegacyBackups() : [];
        RunOnUI(() =>
        {
            lock (_recoveryLock) { ChangeHistoryEntries.Clear(); foreach (var item in history) ChangeHistoryEntries.Add(item); LegacyBackupEntries.Clear(); foreach (var item in legacy) LegacyBackupEntries.Add(item); }
            Notify(nameof(IsChangeLedgerEmpty), nameof(IsLegacyBackupsEmpty), nameof(HasUnreadableSnapshots));
        });
    }

    private void NotifySnapshotSubTabsChanged() => Notify(nameof(IsShowingRawSnapshots), nameof(IsShowingSessionHistory), nameof(IsShowingChangeLedger), nameof(IsShowingLegacyBackups));

    public Task CreateManualRestorePointAsync() => RunBusyAsync(async () =>
    {
        try { var result = await new SystemRestorePointService().CreateRestorePointAsync("Veloce Manual Checkpoint").ConfigureAwait(false); RunOnUI(() => RestorePointBannerMessage = result.Message); ReloadRecoveryLedgers(); AddLog($"[RestorePoint] {result.Message}"); }
        catch (Exception ex) { ShowError(Loc["RestorePoint_CreateBtn"], Loc["Common_Error"], ex.Message); }
    }, Loc["RestorePoint_Creating"]);

    public async Task RestoreLegacyBackupAsync(LegacyBackupEntry? entry)
    {
        if (entry is { CanRestore: true } && _snapshotEngine?.GetAllSnapshots().FirstOrDefault(s => s.Id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase)) is { } snap)
        { await RestoreSnapshotAsync(snap).ConfigureAwait(false); ReloadRecoveryLedgers(); }
    }

    public void DeleteLegacyBackup(LegacyBackupEntry? entry)
    {
        if (entry == null || _snapshotEngine == null || !CreateLegacyBackupService().DeleteEntry(entry)) return;
        ReloadSnapshots(); ReloadRecoveryLedgers(); AddLog($"[LegacyBackup] Deleted {entry.FileName}");
    }

    private static bool ConfirmPrompt(string message, string title, MessageBoxImage icon) =>
        (Application.Current?.MainWindow is { IsLoaded: true } owner ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, icon) : MessageBox.Show(message, title, MessageBoxButton.YesNo, icon)) == MessageBoxResult.Yes;

    public Task RestoreServiceWithConflictCheckAsync(WindowsServiceItem? service) => service == null || _serviceManager == null ? Task.CompletedTask : RunBusyAsync(async () =>
    {
        var result = await _serviceManager.RestoreServiceAsync(service, forceOverwriteConflict: false);
        if (result.ConflictDetected)
        {
            bool confirmed = false;
            RunOnUI(() => confirmed = ConfirmPrompt(result.Message, Loc["Services_ConflictTitle"], MessageBoxImage.Warning));
            if (confirmed) result = await _serviceManager.RestoreServiceAsync(service, forceOverwriteConflict: true);
        }
        AddLog($"[Service Restore] {service.ServiceName}: {result.Message}");
        await RefreshServicesAsync(); ReloadRecoveryLedgers();
        if (!result.Success && !result.ConflictDetected) ShowError(Loc["Service_ControlTitle"], Loc["Services_Btn_RestoreBackup"], result.Message);
    }, Loc["Services_Title"]);

    private async Task ReRegisterDebloatHistoryAsync(DebloatHistoryRecord? record)
    {
        if (record == null) return;
        var (ok, msg) = await DebloatVM.ReRegisterPackageAsync(record);
        AddLog($"[Debloat Recover] {record.Name}: {msg}");
        if (!ok) ShowError(Loc["Debloat_Title"], Loc["Debloat_Btn_ReRegister"], msg);
    }

    private async Task RemoveUnclassifiedFromDrawerAsync()
    {
        if (SelectedDrawerItem is not { CanUnclassifiedAppRemove: true, UnclassifiedRemoveConsent: true, SourceModel: AppxPackageItem pkg }) return;
        var state = await DebloatVM.RemoveUnclassifiedPackageAsync(pkg);
        if (state == DebloatRemovalState.RemoveVerified) RunOnUI(() => IsDrawerOpen = false);
        ReloadRecoveryLedgers();
    }

    public void ExportSettingsPreset()
    {
        var dialog = new SaveFileDialog { Filter = "Veloce Preset (*.veloce-preset.json;*.json)|*.veloce-preset.json;*.json", FileName = $"veloce-preset-{DateTime.Now:yyyyMMdd}.veloce-preset.json" };
        if (dialog.ShowDialog() != true) return;
        try { PresetService.ExportPreset(dialog.FileName, Config, _gameRepo?.GetAllProfiles() ?? Games.ToList()); PresetStatusMessage = string.Format(Loc["Settings_Preset_Exported"], dialog.FileName); AddLog($"[Preset] {PresetStatusMessage}"); }
        catch (Exception ex) { ShowError(Loc["Settings_Preset_Title"], Loc["Common_Error"], ex.Message); }
    }

    public void ImportSettingsPreset()
    {
        var dialog = new OpenFileDialog { Filter = "Veloce Preset (*.veloce-preset.json;*.json)|*.veloce-preset.json;*.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var games = _gameRepo?.GetAllProfiles() ?? Games.ToList();
            var preview = PresetService.PreviewImport(dialog.FileName, Config, games);
            if (!preview.HasChanges) { PresetStatusMessage = Loc["Settings_Preset_NoChanges"]; return; }
            if (!ConfirmPrompt(string.Format(Loc["Settings_Preset_ConfirmImport"], PresetService.FormatPreviewSummary(preview)), Loc["Settings_Preset_Title"], MessageBoxImage.Question)) return;
            var updatedGames = PresetService.ApplyImport(preview, Config, games, g => _gameRepo?.AddOrUpdateProfile(g));
            ReloadGameProfiles(); _selectedTheme = Config.Theme; App.ApplyTheme(Config.Theme); Veloce.App.Controls.Motion.Settings.SetMode(Config.UiAnimationMode); UpdateTelemetryDemand();
            if (_gameDetectionEngine != null) _gameDetectionEngine.LobbyIdleRestoreMinutes = Config.LobbyIdleRestoreMinutes;
            SyncMonitoringSettingsFromConfig();
            if (!App.IsSafeMode) ApplyMonitoringSettings();
            Notify(nameof(SelectedTheme), nameof(Config), nameof(SelectedDnsPreset), nameof(SelectedUiAnimationMode), nameof(IsUiAnimationSystem), nameof(IsUiAnimationOn), nameof(IsUiAnimationOff),
                nameof(CaptureDurationSeconds), nameof(CaptureDurationInput), nameof(CaptureDescriptionText), nameof(QuickStartCaptureText),
                nameof(IsCaptureDuration30), nameof(IsCaptureDuration60), nameof(IsCaptureDuration180), nameof(IsCaptureDuration300),
                nameof(CaptureHotkeyStatusText), nameof(AutoCaptureHintText),
                nameof(LobbyIdleRestoreMinutes), nameof(IsLobbyIdle30), nameof(IsLobbyIdle60), nameof(IsLobbyIdleOff),
                nameof(HardwareMonitoringIntervalMs), nameof(IsTelemetryInterval500), nameof(IsTelemetryInterval1000),
                nameof(IsTelemetryInterval2000), nameof(IsTelemetryInterval5000), nameof(IsTelemetryInterval10000)); _ = RefreshOptimizerStatesAsync();
            CaptureSavedSettingsSnapshot();
            PresetStatusMessage = string.Format(Loc["Settings_Preset_Imported"], preview.Changes.Count, updatedGames.Count); AddLog($"[Preset] {PresetStatusMessage}");
        }
        catch (Exception ex) { ShowError(Loc["Settings_Preset_Title"], Loc["Common_Error"], ex.Message); }
    }
}
