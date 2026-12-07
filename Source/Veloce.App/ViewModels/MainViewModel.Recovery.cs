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
using Veloce.Management;

namespace Veloce.App.ViewModels
{
    public partial class MainViewModel
    {
        private readonly object _recoveryLock = new();
        private string _snapshotActiveSubTab = "Raw"; // Raw, History, Ledger, Legacy
        private string? _restorePointBannerMessage;
        private string? _presetStatusMessage;

        public ObservableCollection<ChangeHistoryEntry> ChangeHistoryEntries { get; } = new();
        public ObservableCollection<LegacyBackupEntry> LegacyBackupEntries { get; } = new();

        public bool IsShowingRawSnapshots => IsShowingSnapshotList && _snapshotActiveSubTab == "Raw";
        public bool IsShowingSessionHistory => IsShowingSnapshotList && _snapshotActiveSubTab == "History";
        public bool IsShowingChangeLedger => IsShowingSnapshotList && _snapshotActiveSubTab == "Ledger";
        public bool IsShowingLegacyBackups => IsShowingSnapshotList && _snapshotActiveSubTab == "Legacy";

        public bool IsChangeLedgerEmpty => ChangeHistoryEntries.Count == 0;
        public bool IsLegacyBackupsEmpty => LegacyBackupEntries.Count == 0;

        public string? RestorePointBannerMessage
        {
            get => _restorePointBannerMessage;
            set
            {
                if (SetProperty(ref _restorePointBannerMessage, value))
                    OnPropertyChanged(nameof(HasRestorePointBanner));
            }
        }
        public bool HasRestorePointBanner => !string.IsNullOrWhiteSpace(_restorePointBannerMessage);

        public string? PresetStatusMessage
        {
            get => _presetStatusMessage;
            set
            {
                if (SetProperty(ref _presetStatusMessage, value))
                    OnPropertyChanged(nameof(HasPresetStatusMessage));
            }
        }
        public bool HasPresetStatusMessage => !string.IsNullOrWhiteSpace(_presetStatusMessage);

        // Forwarding properties for Debloat history & recovery
        public ObservableCollection<DebloatHistoryRecord> DebloatHistory => DebloatVM.DebloatHistory;
        public bool IsShowingDebloatHistory => DebloatVM.IsShowingDebloatHistory;
        public bool IsShowingDebloatPackages => DebloatVM.IsShowingDebloatPackages;
        public bool IsDebloatHistoryEmpty => DebloatVM.IsDebloatHistoryEmpty;

        private ICommand? _showChangeLedgerCommand;
        public ICommand ShowChangeLedgerCommand => _showChangeLedgerCommand ??= new RelayCommand(_ =>
        {
            _snapshotActiveSubTab = "Ledger";
            _sessionHistorySelected = false;
            ReloadRecoveryLedgers();
            RefreshSessionHistory();
        });

        private ICommand? _showLegacyBackupsCommand;
        public ICommand ShowLegacyBackupsCommand => _showLegacyBackupsCommand ??= new RelayCommand(_ =>
        {
            _snapshotActiveSubTab = "Legacy";
            _sessionHistorySelected = false;
            ReloadRecoveryLedgers();
            RefreshSessionHistory();
        });

        private ICommand? _createManualRestorePointCommand;
        public ICommand CreateManualRestorePointCommand => _createManualRestorePointCommand ??=
            new RelayCommand(async _ => await CreateManualRestorePointAsync());

        private ICommand? _restoreLegacyBackupCommand;
        public ICommand RestoreLegacyBackupCommand => _restoreLegacyBackupCommand ??=
            new RelayCommand<LegacyBackupEntry>(async entry => await RestoreLegacyBackupAsync(entry));

        private ICommand? _deleteLegacyBackupCommand;
        public ICommand DeleteLegacyBackupCommand => _deleteLegacyBackupCommand ??=
            new RelayCommand<LegacyBackupEntry>(entry => DeleteLegacyBackup(entry));

        private ICommand? _restoreServiceCommand;
        public ICommand RestoreServiceCommand => _restoreServiceCommand ??=
            new RelayCommand<WindowsServiceItem>(async svc => await RestoreServiceWithConflictCheckAsync(svc));

        private ICommand? _reRegisterDebloatCommand;
        public ICommand ReRegisterDebloatCommand => _reRegisterDebloatCommand ??=
            new RelayCommand<DebloatHistoryRecord>(async rec => await ReRegisterDebloatHistoryAsync(rec));

        private ICommand? _openDebloatStoreCommand;
        public ICommand OpenDebloatStoreCommand => _openDebloatStoreCommand ??=
            new RelayCommand<DebloatHistoryRecord>(rec => { if (rec != null) DebloatVM.OpenStoreRecoveryPage(rec); });

        private ICommand? _removeUnclassifiedDebloatFromDrawerCommand;
        public ICommand RemoveUnclassifiedDebloatFromDrawerCommand => _removeUnclassifiedDebloatFromDrawerCommand ??=
            new RelayCommand(async _ => await RemoveUnclassifiedFromDrawerAsync(),
                _ => SelectedDrawerItem is { CanUnclassifiedAppRemove: true, UnclassifiedRemoveConsent: true, SourceModel: AppxPackageItem });

        private ICommand? _exportPresetCommand;
        public ICommand ExportPresetCommand => _exportPresetCommand ??= new RelayCommand(_ => ExportSettingsPreset());

        private ICommand? _importPresetCommand;
        public ICommand ImportPresetCommand => _importPresetCommand ??= new RelayCommand(_ => ImportSettingsPreset());

        internal void ReloadRecoveryLedgers()
        {
            var history = _snapshotEngine != null
                ? new ChangeHistoryService(_snapshotEngine).GetUnifiedHistory()
                : Array.Empty<ChangeHistoryEntry>();
            var legacy = _snapshotEngine != null
                ? new LegacyBackupService(_snapshotEngine, Veloce.Core.Storage.VeloceDataPaths.SnapshotsDirectory,
                    Veloce.Core.Storage.VeloceDataPaths.QuarantineDirectory).GetLegacyBackups()
                : Array.Empty<LegacyBackupEntry>();

            RunOnUI(() =>
            {
                lock (_recoveryLock)
                {
                    ChangeHistoryEntries.Clear();
                    foreach (var item in history)
                        ChangeHistoryEntries.Add(item);

                    LegacyBackupEntries.Clear();
                    foreach (var item in legacy)
                        LegacyBackupEntries.Add(item);
                }
                OnPropertyChanged(nameof(IsChangeLedgerEmpty));
                OnPropertyChanged(nameof(IsLegacyBackupsEmpty));
            });
        }

        private void NotifySnapshotSubTabsChanged()
        {
            OnPropertyChanged(nameof(IsShowingRawSnapshots));
            OnPropertyChanged(nameof(IsShowingSessionHistory));
            OnPropertyChanged(nameof(IsShowingChangeLedger));
            OnPropertyChanged(nameof(IsShowingLegacyBackups));
        }

        public async Task CreateManualRestorePointAsync()
        {
            BeginBusy(Loc["RestorePoint_Creating"]);
            try
            {
                var result = await new SystemRestorePointService().CreateRestorePointAsync("Veloce Manual Checkpoint").ConfigureAwait(false);
                RunOnUI(() => RestorePointBannerMessage = result.Message);
                ReloadRecoveryLedgers();
                AddLog($"[RestorePoint] {result.Message}");
            }
            catch (Exception ex)
            {
                ShowError(Loc["RestorePoint_CreateBtn"], Loc["Common_Error"], ex.Message);
            }
            finally
            {
                EndBusy();
            }
        }

        public async Task RestoreLegacyBackupAsync(LegacyBackupEntry? entry)
        {
            if (entry == null || !entry.CanRestore || _snapshotEngine == null) return;
            var snap = _snapshotEngine.GetAllSnapshots().FirstOrDefault(s => string.Equals(s.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
            if (snap != null)
            {
                await RestoreSnapshotAsync(snap).ConfigureAwait(false);
                ReloadRecoveryLedgers();
            }
        }

        public void DeleteLegacyBackup(LegacyBackupEntry? entry)
        {
            if (entry == null || _snapshotEngine == null) return;
            var svc = new LegacyBackupService(_snapshotEngine, Veloce.Core.Storage.VeloceDataPaths.SnapshotsDirectory,
                Veloce.Core.Storage.VeloceDataPaths.QuarantineDirectory);
            if (svc.DeleteEntry(entry))
            {
                ReloadSnapshots();
                ReloadRecoveryLedgers();
                AddLog($"[LegacyBackup] Deleted {entry.FileName}");
            }
        }

        public async Task RestoreServiceWithConflictCheckAsync(WindowsServiceItem? service)
        {
            if (service == null || _serviceManager == null) return;
            BeginBusy(Loc["Services_Title"]);
            try
            {
                var result = await _serviceManager.RestoreServiceAsync(service, forceOverwriteConflict: false);
                if (result.ConflictDetected)
                {
                    bool confirmed = false;
                    RunOnUI(() =>
                    {
                        var owner = Application.Current?.MainWindow;
                        var choice = owner != null
                            ? MessageBox.Show(owner, result.Message, Loc["Services_ConflictTitle"], MessageBoxButton.YesNo, MessageBoxImage.Warning)
                            : MessageBox.Show(result.Message, Loc["Services_ConflictTitle"], MessageBoxButton.YesNo, MessageBoxImage.Warning);
                        confirmed = choice == MessageBoxResult.Yes;
                    });

                    if (confirmed)
                    {
                        result = await _serviceManager.RestoreServiceAsync(service, forceOverwriteConflict: true);
                    }
                }

                AddLog($"[Service Restore] {service.ServiceName}: {result.Message}");
                await RefreshServicesAsync();
                ReloadRecoveryLedgers();

                if (!result.Success && !result.ConflictDetected)
                    ShowError(Loc["Service_ControlTitle"], Loc["Service_StopFailedSummary"], result.Message);
            }
            finally
            {
                EndBusy();
            }
        }

        private async Task ReRegisterDebloatHistoryAsync(DebloatHistoryRecord? record)
        {
            if (record == null) return;
            var (success, message) = await DebloatVM.ReRegisterPackageAsync(record);
            AddLog($"[Debloat Recover] {record.Name}: {message}");
            if (!success)
            {
                ShowError(Loc["Debloat_Title"], Loc["Debloat_Btn_ReRegister"], message);
            }
        }

        private async Task RemoveUnclassifiedFromDrawerAsync()
        {
            if (SelectedDrawerItem is not { CanUnclassifiedAppRemove: true, UnclassifiedRemoveConsent: true, SourceModel: AppxPackageItem pkg })
                return;

            await DebloatVM.RemoveUnclassifiedPackageAsync(pkg);
            RunOnUI(() => IsDrawerOpen = false);
            ReloadRecoveryLedgers();
        }

        public void ExportSettingsPreset()
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Veloce Preset (*.veloce-preset.json;*.json)|*.veloce-preset.json;*.json",
                FileName = $"veloce-preset-{DateTime.Now:yyyyMMdd}.veloce-preset.json"
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                var games = _gameRepo?.GetAllProfiles() ?? Games.ToList();
                PresetService.ExportPreset(dialog.FileName, Config, games);
                PresetStatusMessage = string.Format(Loc["Settings_Preset_Exported"], dialog.FileName);
                AddLog($"[Preset] {PresetStatusMessage}");
            }
            catch (Exception ex)
            {
                ShowError(Loc["Settings_Preset_Title"], Loc["Common_Error"], ex.Message);
            }
        }

        public void ImportSettingsPreset()
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Veloce Preset (*.veloce-preset.json;*.json)|*.veloce-preset.json;*.json"
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                var games = _gameRepo?.GetAllProfiles() ?? Games.ToList();
                var preview = PresetService.PreviewImport(dialog.FileName, Config, games);
                if (!preview.HasChanges)
                {
                    PresetStatusMessage = Loc["Settings_Preset_NoChanges"];
                    return;
                }

                string summary = PresetService.FormatPreviewSummary(preview);
                string confirmText = string.Format(Loc["Settings_Preset_ConfirmImport"], summary);
                var owner = Application.Current?.MainWindow;
                var decision = owner != null
                    ? MessageBox.Show(owner, confirmText, Loc["Settings_Preset_Title"], MessageBoxButton.YesNo, MessageBoxImage.Question)
                    : MessageBox.Show(confirmText, Loc["Settings_Preset_Title"], MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (decision != MessageBoxResult.Yes) return;

                var updatedGames = PresetService.ApplyImport(
                    preview,
                    Config,
                    games,
                    g => _gameRepo?.AddOrUpdateProfile(g));

                ReloadGameProfiles();
                _selectedTheme = Config.Theme;
                OnPropertyChanged(nameof(SelectedTheme));
                App.ApplyTheme(Config.Theme);
                OnPropertyChanged(nameof(Config));
                OnPropertyChanged(nameof(SelectedDnsPreset));
                _ = RefreshOptimizerStatesAsync();

                PresetStatusMessage = string.Format(Loc["Settings_Preset_Imported"], preview.Changes.Count, updatedGames.Count);
                AddLog($"[Preset] {PresetStatusMessage}");
            }
            catch (Exception ex)
            {
                ShowError(Loc["Settings_Preset_Title"], Loc["Common_Error"], ex.Message);
            }
        }
    }
}
