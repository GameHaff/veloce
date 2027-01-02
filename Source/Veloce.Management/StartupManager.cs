using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Logging;
using Veloce.Core.Metadata;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Storage;

namespace Veloce.Management;

public class StartupItem
{
    public string Name { get; set; } = string.Empty;
    public string Command { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public bool Use32BitView { get; set; }
    public string LocationDisplay => !ManagementSupport.IsKorean ? Location : Location switch
    {
        "Registry (User)" => "레지스트리 (사용자)",
        "Registry (System)" => "레지스트리 (시스템)",
        "Startup Folder" => "시작 프로그램 폴더",
        _ => Location
    };
    public bool IsEnabled { get; set; } = true;
    public string StatusDisplay => ManagementSupport.IsKorean ? (IsEnabled ? "활성화" : "비활성화") : (IsEnabled ? "Enabled" : "Disabled");
    public string Impact { get; set; } = "Medium Impact";
    public string ImpactDisplay =>
        Impact.Contains("High", StringComparison.OrdinalIgnoreCase) ? ManagementSupport.L("높음", "High") :
        Impact.Contains("Low", StringComparison.OrdinalIgnoreCase) ? ManagementSupport.L("낮음", "Low") : ManagementSupport.L("중간", "Medium");
    public string Publisher { get; set; } = "소프트웨어 게시자";
    public string RoleDescription { get; set; } = string.Empty;
    public string ImpactDescription { get; set; } = string.Empty;
    public string RecommendationText { get; set; } = "선택 사항";
    public string RiskText { get; set; } = "낮음";
    public string RiskLevel { get; set; } = "Low";
    public string RecommendationCode { get; set; } = "Optional";
    public bool IsProtected { get; set; }
    public bool RequiresElevation => string.Equals(Location, "Registry (System)", StringComparison.OrdinalIgnoreCase);
}

public class StartupManager
{
    private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string DisabledRunKey = @"Software\Veloce\DisabledStartup";
    private static readonly object BackupLock = new();
    private static readonly object HklmToggleLock = new();
    private static string DisabledFolder => Path.Combine(VeloceDataPaths.GetBaseDirectory(), "DisabledStartup");
    private static string StartupBackupPath() => VeloceDataPaths.GetManagementBackupPath("startup.json");
    private readonly PowerBrokerClient _brokerClient;

    public StartupManager() : this(new PowerBrokerClient()) { }

    internal StartupManager(PowerBrokerClient brokerClient)
    {
        _brokerClient = brokerClient;
        try { Directory.CreateDirectory(DisabledFolder); } catch { }
    }

    public Task<List<StartupItem>> GetStartupItemsAsync() => Task.Run(() =>
    {
        var list = new List<StartupItem>();
        ReadRegistryRunItems(list, Registry.CurrentUser, "Registry (User)", use32Bit: false);
        using (var hklm64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            ReadRegistryRunItems(list, hklm64, "Registry (System)", use32Bit: false);
        if (Environment.Is64BitOperatingSystem)
            using (var hklm32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                ReadRegistryRunItems(list, hklm32, "Registry (System)", use32Bit: true);

        ReadFolderItems(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), isEnabled: true);
        ReadFolderItems(list, DisabledFolder, isEnabled: false);
        return list;
    });

    private static void ReadRegistryRunItems(List<StartupItem> target, RegistryKey root, string location, bool use32Bit)
    {
        ReadRegistryKey(target, root, RunRegistryKey, location, isEnabled: true, use32Bit);
        ReadRegistryKey(target, root, DisabledRunKey, location, isEnabled: false, use32Bit);
    }

    private static void ReadRegistryKey(List<StartupItem> target, RegistryKey root, string subKey, string location, bool isEnabled, bool use32Bit)
    {
        try
        {
            using var key = root.OpenSubKey(subKey, false);
            if (key == null) return;
            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name) || target.Any(e =>
                    e.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    e.Location.Equals(location, StringComparison.OrdinalIgnoreCase) &&
                    e.IsEnabled == isEnabled && e.Use32BitView == use32Bit))
                    continue;
                string command = key.GetValue(name, string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? string.Empty;
                target.Add(BuildStartupItem(name, command, location, isEnabled, use32Bit));
            }
        }
        catch { }
    }

    private static void ReadFolderItems(List<StartupItem> target, string folder, bool isEnabled)
    {
        try
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
            foreach (var file in Directory.GetFiles(folder))
            {
                string fileName = Path.GetFileName(file);
                if (string.Equals(fileName, "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                    if ((attrs & (FileAttributes.Hidden | FileAttributes.System)) == (FileAttributes.Hidden | FileAttributes.System)) continue;
                }
                catch { continue; }
                target.Add(BuildStartupItem(Path.GetFileNameWithoutExtension(file), file, "Startup Folder", isEnabled, use32Bit: false));
            }
        }
        catch { }
    }

    private static StartupItem BuildStartupItem(string name, string command, string location, bool isEnabled, bool use32Bit)
    {
        var exp = ExplanationMetadataRepository.GetStartupExplanation(name);
        return new()
        {
            Name = name, Command = command, Location = location, Use32BitView = use32Bit, IsEnabled = isEnabled, Impact = EstimateImpact(name),
            Publisher = exp.Publisher, RoleDescription = exp.RoleDescription, ImpactDescription = exp.ImpactDescription,
            RecommendationText = exp.RecommendationText, RiskText = exp.RiskText, RiskLevel = exp.RiskLevel,
            RecommendationCode = exp.RecommendationCode, IsProtected = exp.IsProtected
        };
    }

    public async Task<(bool Success, string Message)> ToggleStartupItemAsync(StartupItem item)
    {
        if (item.IsProtected || ExplanationMetadataRepository.GetStartupExplanation(item.Name).IsProtected)
        {
            Logger.Warning($"Attempted to modify protected startup item '{item.Name}'. Operation blocked.", "StartupManager");
            return (false, ManagementSupport.L("보호된 시작 프로그램은 변경할 수 없습니다.", "Protected startup item cannot be modified."));
        }

        return await Task.Run(() =>
        {
            try
            {
                if (item.Location == "Registry (User)") return ToggleHkcuItem(item);
                if (item.Location == "Registry (System)") return ToggleHklmItem(item);
                if (item.Location == "Startup Folder") return ToggleFolderItem(item);
                return (false, ManagementSupport.L("지원되지 않는 시작 프로그램 위치입니다.", "Unsupported startup item location."));
            }
            catch (OperationCanceledException) { return (false, ManagementSupport.L("관리자 권한 승인이 취소되었습니다.", "Administrator approval was cancelled.")); }
            catch (Exception ex) { Logger.Error($"Error toggling startup item {item.Name}: {ex.Message}", "StartupManager"); return (false, ex.Message); }
        });
    }

    private static (bool Success, string Message) ToggleHkcuItem(StartupItem item)
    {
        if (item.IsEnabled)
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(RunRegistryKey, true);
            using var disabledKey = Registry.CurrentUser.CreateSubKey(DisabledRunKey);
            if (runKey == null || disabledKey == null)
                return (false, ManagementSupport.L("시작 프로그램 레지스트리 키를 열 수 없습니다.", "Could not open user Run registry key."));
            object? rawVal = runKey.GetValue(item.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (rawVal == null)
                return (false, ManagementSupport.L("대상 시작 프로그램 항목을 찾을 수 없습니다.", "Startup registry entry no longer exists."));
            disabledKey.SetValue(item.Name, rawVal, runKey.GetValueKind(item.Name));
            runKey.DeleteValue(item.Name, false);
            item.IsEnabled = false;
            Logger.Info($"Disabled startup registry item: {item.Name}", "StartupManager");
            return (true, ManagementSupport.L($"시작 프로그램 '{item.Name}'이(가) 비활성화되었습니다.", $"Disabled startup item '{item.Name}'"));
        }

        using (var runKey = Registry.CurrentUser.CreateSubKey(RunRegistryKey))
        using (var disabledKey = Registry.CurrentUser.OpenSubKey(DisabledRunKey, true))
        {
            if (runKey == null || disabledKey == null)
                return (false, ManagementSupport.L("비활성화된 시작 프로그램 백업을 찾을 수 없습니다.", "Disabled startup backup key is unavailable."));
            object? rawVal = disabledKey.GetValue(item.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (rawVal == null)
                return (false, ManagementSupport.L("비활성화된 시작 프로그램 항목을 찾을 수 없습니다.", "Disabled startup registry entry no longer exists."));
            runKey.SetValue(item.Name, rawVal, disabledKey.GetValueKind(item.Name));
            disabledKey.DeleteValue(item.Name, false);
        }
        item.IsEnabled = true;
        Logger.Info($"Enabled startup registry item: {item.Name}", "StartupManager");
        return (true, ManagementSupport.L($"시작 프로그램 '{item.Name}'이(가) 활성화되었습니다.", $"Enabled startup item '{item.Name}'"));
    }

    private (bool Success, string Message) ToggleHklmItem(StartupItem item)
    {
        lock (HklmToggleLock)
        {
            bool targetEnabled = !item.IsEnabled;
            bool hadValueBefore = TryReadHklmRawValue(item.Name, item.Use32BitView, item.IsEnabled, out string valueBefore, out string kindStr);
            StartupBackupRecord? priorCompleted = RecordHklmStartupBackup(item, targetEnabled, kindStr);
            void RollbackIfUnchanged()
            {
                if (priorCompleted != null)
                {
                    ManagementSupport.MutateList<StartupBackupRecord>(BackupLock, StartupBackupPath, records =>
                    {
                        records.RemoveAll(r => r.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase) && r.Use32BitView == item.Use32BitView);
                        records.Add(priorCompleted);
                    });
                    return;
                }
                if (OperatingSystem.IsWindows() && hadValueBefore)
                {
                    try
                    {
                        bool stillSame = TryReadHklmRawValue(item.Name, item.Use32BitView, item.IsEnabled, out string currentVal, out _) &&
                                         string.Equals(currentVal, valueBefore, StringComparison.Ordinal);
                        if (!stillSame) return;
                    }
                    catch { return; }
                }
                RemoveHklmStartupBackup(item);
            }

            PowerBrokerActionResult execResult;
            try
            {
                execResult = ManagementSupport.ExecuteSingleBroker(_brokerClient, new PowerBrokerActionItem
                {
                    ActionType = PowerBrokerActionType.ToggleHklmStartup,
                    EntryName = item.Name, Use32BitView = item.Use32BitView, TargetEnabled = targetEnabled
                });
            }
            catch { RollbackIfUnchanged(); throw; }
            if (execResult.Outcome != PowerBrokerOutcome.Applied) { RollbackIfUnchanged(); return (false, execResult.Message); }

            ManagementSupport.MutateList<StartupBackupRecord>(BackupLock, StartupBackupPath, records =>
            {
                if (records.FirstOrDefault(r => r.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase) && r.Use32BitView == item.Use32BitView) is { } match)
                    match.IsPendingOrApplied = false;
            });
            item.IsEnabled = targetEnabled;
            Logger.Info($"Toggled HKLM startup item '{item.Name}' -> Enabled={item.IsEnabled}", "StartupManager");
            return (true, item.IsEnabled
                ? ManagementSupport.L($"시스템 시작 프로그램 '{item.Name}'이(가) 활성화되었습니다.", $"Enabled system startup item '{item.Name}'")
                : ManagementSupport.L($"시스템 시작 프로그램 '{item.Name}'이(가) 비활성화되었습니다.", $"Disabled system startup item '{item.Name}'"));
        }
    }

    private static (bool Success, string Message) ToggleFolderItem(StartupItem item)
    {
        string startupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        if (string.IsNullOrWhiteSpace(startupFolder))
            return (false, ManagementSupport.L("시작 프로그램 폴더 경로를 확인할 수 없습니다.", "Could not resolve the Startup folder."));

        string srcDir = item.IsEnabled ? startupFolder : DisabledFolder;
        string dstDir = item.IsEnabled ? DisabledFolder : startupFolder;
        if (!TryResolveContainedFile(item.Command, srcDir, out string src, out string fileName))
            return (false, ManagementSupport.L("유효하지 않거나 보호된 시작 폴더 경로입니다.", "Invalid or out-of-scope startup folder item path."));
        if (PowerBrokerProtocol.HasReparsePointInPath(dstDir))
            return (false, ManagementSupport.L("대상 시작 폴더 경로에 안전하지 않은 링크가 있습니다.", "Target startup folder contains a reparse point."));

        Directory.CreateDirectory(dstDir);
        if (PowerBrokerProtocol.HasReparsePointInPath(dstDir))
            return (false, ManagementSupport.L("대상 시작 폴더 경로에 안전하지 않은 링크가 있습니다.", "Target startup folder contains a reparse point."));
        string dst = Path.Combine(dstDir, fileName);
        if (File.Exists(dst))
            return (false, ManagementSupport.L("대상 위치에 동일한 파일이 이미 있습니다.", "A startup file with the same name already exists in the target folder."));

        File.Move(src, dst, overwrite: false);
        item.Command = dst;
        item.IsEnabled = !item.IsEnabled;
        Logger.Info($"{(item.IsEnabled ? "Restored startup shortcut" : "Moved startup shortcut to disabled storage")}: {fileName}", "StartupManager");
        return (true, item.IsEnabled
            ? ManagementSupport.L($"시작 폴더 항목 '{item.Name}'이(가) 활성화되었습니다.", $"Enabled startup folder item '{item.Name}'")
            : ManagementSupport.L($"시작 폴더 항목 '{item.Name}'이(가) 비활성화되었습니다.", $"Disabled startup folder item '{item.Name}'"));
    }

    private static bool TryReadHklmRawValue(string name, bool use32BitView, bool isEnabled, out string rawString, out string kindStr)
    {
        rawString = string.Empty;
        kindStr = "String";
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, use32BitView ? RegistryView.Registry32 : RegistryView.Registry64);
            using var key = hklm.OpenSubKey(isEnabled ? RunRegistryKey : DisabledRunKey, false);
            var val = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (val == null) return false;
            rawString = val.ToString() ?? string.Empty;
            kindStr = key!.GetValueKind(name).ToString();
            return true;
        }
        catch { return false; }
    }

    private static void RemoveHklmStartupBackup(StartupItem item) => ManagementSupport.MutateList<StartupBackupRecord>(BackupLock, StartupBackupPath, records =>
        records.RemoveAll(r => r.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase) && r.Use32BitView == item.Use32BitView));

    private static StartupBackupRecord? RecordHklmStartupBackup(StartupItem item, bool targetEnabled, string kindStr)
    {
        StartupBackupRecord? priorCompleted = null;
        ManagementSupport.MutateList<StartupBackupRecord>(BackupLock, StartupBackupPath, records =>
        {
            var existing = records.FirstOrDefault(r => r.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase) && r.Use32BitView == item.Use32BitView);
            if (existing is { IsPendingOrApplied: false })
                priorCompleted = new StartupBackupRecord
                {
                    Name = existing.Name, Location = existing.Location, Use32BitView = existing.Use32BitView,
                    OriginalValueKind = existing.OriginalValueKind, OriginalValue = existing.OriginalValue,
                    TargetEnabled = existing.TargetEnabled, IsPendingOrApplied = false, ChangedAtUtc = existing.ChangedAtUtc
                };
            records.RemoveAll(r => r.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase) && r.Use32BitView == item.Use32BitView);
            records.Add(new StartupBackupRecord
            {
                Name = item.Name, Location = item.Location, Use32BitView = item.Use32BitView,
                OriginalValueKind = kindStr, OriginalValue = item.Command,
                TargetEnabled = targetEnabled, IsPendingOrApplied = true, ChangedAtUtc = DateTime.UtcNow
            });
        });
        return priorCompleted;
    }

    internal static bool TryResolveContainedFile(string candidatePath, string expectedDirectory, out string fullPath, out string fileName)
    {
        fullPath = fileName = string.Empty;
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(expectedDirectory)) return false;
        try
        {
            string trimmedDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expectedDirectory));
            string resolved = Path.GetFullPath(candidatePath);
            string? parentDir = Path.GetDirectoryName(resolved);
            if (string.IsNullOrEmpty(parentDir) || !string.Equals(Path.TrimEndingDirectorySeparator(parentDir), trimmedDir, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(resolved) || PowerBrokerProtocol.HasReparsePointInPath(resolved))
                return false;
            fileName = Path.GetFileName(resolved);
            if (string.IsNullOrWhiteSpace(fileName)) return false;
            fullPath = resolved;
            return true;
        }
        catch { return false; }
    }

    private static string EstimateImpact(string name) =>
        ContainsAny(name, "Steam", "Discord", "Epic", "Riot") ? "High Impact" :
        ContainsAny(name, "Audio", "Sound", "NVIDIA") ? "Low Impact" : "Medium Impact";

    private static bool ContainsAny(string text, params string[] terms) =>
        terms.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));
}
