using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Localization;
using Veloce.Core.Logging;
using Veloce.Core.Metadata;
using Veloce.Core.Models;
using Veloce.Core.PowerBroker;
using Veloce.Core.Storage;

namespace Veloce.Management
{
    public class StartupItem
    {
        public string Name { get; set; } = string.Empty;
        public string Command { get; set; } = string.Empty;
        public string Location { get; set; } = string.Empty;
        public bool Use32BitView { get; set; }
        public string LocationDisplay => LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
            ? (Location switch
            {
                "Registry (User)" => "레지스트리 (사용자)",
                "Registry (System)" => "레지스트리 (시스템)",
                "Startup Folder" => "시작 프로그램 폴더",
                _ => Location
            })
            : Location;
        public bool IsEnabled { get; set; } = true;
        public string StatusDisplay => LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
            ? (IsEnabled ? "활성화" : "비활성화")
            : (IsEnabled ? "Enabled" : "Disabled");
        public string Impact { get; set; } = "Medium Impact";
        public string ImpactDisplay => LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase)
            ? (Impact.Contains("High", StringComparison.OrdinalIgnoreCase) ? "높음" :
               Impact.Contains("Low", StringComparison.OrdinalIgnoreCase) ? "낮음" : "중간")
            : (Impact.Contains("High", StringComparison.OrdinalIgnoreCase) ? "High" :
               Impact.Contains("Low", StringComparison.OrdinalIgnoreCase) ? "Low" : "Medium");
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
        private static string DisabledFolder => Path.Combine(VeloceDataPaths.GetBaseDirectory(), "DisabledStartup");

        private readonly PowerBrokerClient _brokerClient;

        public StartupManager() : this(new PowerBrokerClient()) { }

        internal StartupManager(PowerBrokerClient brokerClient)
        {
            _brokerClient = brokerClient;
            try
            {
                if (!Directory.Exists(DisabledFolder))
                    Directory.CreateDirectory(DisabledFolder);
            }
            catch { }
        }

        public Task<List<StartupItem>> GetStartupItemsAsync()
        {
            return Task.Run(() =>
            {
                var list = new List<StartupItem>();

                // 1. HKCU Run (Active)
                ReadRegistryRunItems(list, Registry.CurrentUser, RunRegistryKey, "Registry (User)", isEnabled: true, use32Bit: false);

                // 2. HKCU Disabled Run (Inactive)
                ReadRegistryRunItems(list, Registry.CurrentUser, DisabledRunKey, "Registry (User)", isEnabled: false, use32Bit: false);

                // 3. HKLM Run (Active - 64-bit & 32-bit views)
                using (var hklm64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                {
                    ReadRegistryRunItems(list, hklm64, RunRegistryKey, "Registry (System)", isEnabled: true, use32Bit: false);
                    ReadRegistryRunItems(list, hklm64, DisabledRunKey, "Registry (System)", isEnabled: false, use32Bit: false);
                }

                if (Environment.Is64BitOperatingSystem)
                {
                    using var hklm32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
                    ReadRegistryRunItems(list, hklm32, RunRegistryKey, "Registry (System)", isEnabled: true, use32Bit: true);
                    ReadRegistryRunItems(list, hklm32, DisabledRunKey, "Registry (System)", isEnabled: false, use32Bit: true);
                }

                // 4. Startup Folder (Active)
                try
                {
                    string startupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                    if (Directory.Exists(startupFolder))
                    {
                        foreach (var file in Directory.GetFiles(startupFolder))
                        {
                            string n = Path.GetFileNameWithoutExtension(file);
                            var exp = ExplanationMetadataRepository.GetStartupExplanation(n);
                            list.Add(BuildStartupItem(n, file, "Startup Folder", isEnabled: true, use32Bit: false, exp));
                        }
                    }
                }
                catch { }

                // 5. Disabled Startup Folder (Inactive)
                try
                {
                    if (Directory.Exists(DisabledFolder))
                    {
                        foreach (var file in Directory.GetFiles(DisabledFolder))
                        {
                            string n = Path.GetFileNameWithoutExtension(file);
                            var exp = ExplanationMetadataRepository.GetStartupExplanation(n);
                            list.Add(BuildStartupItem(n, file, "Startup Folder", isEnabled: false, use32Bit: false, exp));
                        }
                    }
                }
                catch { }

                return list;
            });
        }

        private static void ReadRegistryRunItems(List<StartupItem> target, RegistryKey root, string subKey, string location, bool isEnabled, bool use32Bit)
        {
            try
            {
                using var key = root.OpenSubKey(subKey, false);
                if (key == null) return;
                foreach (var name in key.GetValueNames())
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (target.Any(existing =>
                        string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(existing.Location, location, StringComparison.OrdinalIgnoreCase) &&
                        existing.IsEnabled == isEnabled &&
                        existing.Use32BitView == use32Bit))
                        continue;

                    var exp = ExplanationMetadataRepository.GetStartupExplanation(name);
                    string command = key.GetValue(name, string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? string.Empty;
                    target.Add(BuildStartupItem(name, command, location, isEnabled, use32Bit, exp));
                }
            }
            catch { }
        }

        private static StartupItem BuildStartupItem(string name, string command, string location, bool isEnabled, bool use32Bit, ItemExplanation exp) =>
            new()
            {
                Name = name,
                Command = command,
                Location = location,
                Use32BitView = use32Bit,
                IsEnabled = isEnabled,
                Impact = EstimateImpact(name),
                Publisher = exp.Publisher,
                RoleDescription = exp.RoleDescription,
                ImpactDescription = exp.ImpactDescription,
                RecommendationText = exp.RecommendationText,
                RiskText = exp.RiskText,
                RiskLevel = exp.RiskLevel,
                RecommendationCode = exp.RecommendationCode,
                IsProtected = exp.IsProtected
            };

        public async Task<(bool Success, string Message)> ToggleStartupItemAsync(StartupItem item)
        {
            bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
            if (item.IsProtected)
            {
                Logger.Warning($"Attempted to modify protected startup item '{item.Name}'. Operation blocked.", "StartupManager");
                return (false, isKr ? "보호된 시작 프로그램은 변경할 수 없습니다." : "Protected startup item cannot be modified.");
            }

            return await Task.Run(() =>
            {
                try
                {
                    if (item.Location == "Registry (User)")
                    {
                        if (item.IsEnabled)
                        {
                            using var runKey = Registry.CurrentUser.OpenSubKey(RunRegistryKey, true);
                            using var disabledKey = Registry.CurrentUser.CreateSubKey(DisabledRunKey);
                            if (runKey == null)
                                return (false, isKr ? "시작 프로그램 레지스트리 키를 열 수 없습니다." : "Could not open user Run registry key.");

                            object? rawVal = runKey.GetValue(item.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                            if (rawVal == null)
                                return (false, isKr ? "대상 시작 프로그램 항목을 찾을 수 없습니다." : "Startup registry entry no longer exists.");

                            RegistryValueKind kind = runKey.GetValueKind(item.Name);
                            if (disabledKey.GetValue(item.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) == null)
                                disabledKey.SetValue(item.Name, rawVal, kind);

                            runKey.DeleteValue(item.Name, false);
                            item.IsEnabled = false;
                            Logger.Info($"Disabled startup registry item: {item.Name}", "StartupManager");
                            return (true, isKr ? $"시작 프로그램 '{item.Name}'이(가) 비활성화되었습니다." : $"Disabled startup item '{item.Name}'");
                        }
                        else
                        {
                            using var runKey = Registry.CurrentUser.CreateSubKey(RunRegistryKey);
                            using var disabledKey = Registry.CurrentUser.OpenSubKey(DisabledRunKey, true);

                            object? rawVal = disabledKey?.GetValue(item.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                            RegistryValueKind kind = rawVal != null && disabledKey != null
                                ? disabledKey.GetValueKind(item.Name)
                                : RegistryValueKind.String;

                            runKey.SetValue(item.Name, rawVal ?? item.Command, kind);
                            disabledKey?.DeleteValue(item.Name, false);
                            item.IsEnabled = true;
                            Logger.Info($"Enabled startup registry item: {item.Name}", "StartupManager");
                            return (true, isKr ? $"시작 프로그램 '{item.Name}'이(가) 활성화되었습니다." : $"Enabled startup item '{item.Name}'");
                        }
                    }

                    if (item.Location == "Registry (System)")
                    {
                        bool targetEnabled = !item.IsEnabled;
                        RecordHklmStartupBackup(item, targetEnabled);

                        var action = new PowerBrokerActionItem
                        {
                            ActionType = PowerBrokerActionType.ToggleHklmStartup,
                            EntryName = item.Name,
                            Use32BitView = item.Use32BitView,
                            TargetEnabled = targetEnabled
                        };

                        PowerBrokerActionResult execResult;
                        if (_brokerClient.IsElevatedInstance)
                        {
                            execResult = ElevatedActionExecutor.ExecuteAction(0, action, _ => null);
                        }
                        else
                        {
                            var brokerResult = _brokerClient.ExecuteBatchAsync(new[] { action }).GetAwaiter().GetResult();
                            execResult = brokerResult.ActionResults.FirstOrDefault() ?? new PowerBrokerActionResult
                            {
                                Outcome = brokerResult.Outcome,
                                Message = brokerResult.Message
                            };
                        }

                        if (execResult.Outcome != PowerBrokerOutcome.Applied)
                        {
                            return (false, execResult.Message);
                        }

                        MarkHklmStartupCompleted(item);
                        item.IsEnabled = targetEnabled;
                        Logger.Info($"Toggled HKLM startup item '{item.Name}' -> Enabled={item.IsEnabled}", "StartupManager");
                        return (true, item.IsEnabled
                            ? (isKr ? $"시스템 시작 프로그램 '{item.Name}'이(가) 활성화되었습니다." : $"Enabled system startup item '{item.Name}'")
                            : (isKr ? $"시스템 시작 프로그램 '{item.Name}'이(가) 비활성화되었습니다." : $"Disabled system startup item '{item.Name}'"));
                    }

                    if (item.Location == "Startup Folder")
                    {
                        string startupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                        if (string.IsNullOrWhiteSpace(startupFolder))
                            return (false, isKr ? "시작 프로그램 폴더 경로를 확인할 수 없습니다." : "Could not resolve the Startup folder.");

                        string expectedSrcDir = item.IsEnabled ? startupFolder : DisabledFolder;
                        string expectedDstDir = item.IsEnabled ? DisabledFolder : startupFolder;
                        if (!TryResolveContainedFile(item.Command, expectedSrcDir, out string src, out string fileName))
                            return (false, isKr ? "유효하지 않거나 보호된 시작 폴더 경로입니다." : "Invalid or out-of-scope startup folder item path.");

                        Directory.CreateDirectory(expectedDstDir);
                        string dst = Path.Combine(expectedDstDir, fileName);
                        if (File.Exists(dst))
                            return (false, isKr ? "대상 위치에 동일한 파일이 이미 있습니다." : "A startup file with the same name already exists in the target folder.");

                        File.Move(src, dst, overwrite: false);
                        item.Command = dst;
                        item.IsEnabled = !item.IsEnabled;
                        Logger.Info($"{(item.IsEnabled ? "Restored startup shortcut" : "Moved startup shortcut to disabled storage")}: {fileName}", "StartupManager");
                        return (true, item.IsEnabled
                            ? (isKr ? $"시작 폴더 항목 '{item.Name}'이(가) 활성화되었습니다." : $"Enabled startup folder item '{item.Name}'")
                            : (isKr ? $"시작 폴더 항목 '{item.Name}'이(가) 비활성화되었습니다." : $"Disabled startup folder item '{item.Name}'"));
                    }

                    return (false, isKr ? "지원되지 않는 시작 프로그램 위치입니다." : "Unsupported startup item location.");
                }
                catch (OperationCanceledException)
                {
                    return (false, isKr ? "관리자 권한 승인이 취소되었습니다." : "Administrator approval was cancelled.");
                }
                catch (Exception ex)
                {
                    Logger.Error($"Error toggling startup item {item.Name}: {ex.Message}", "StartupManager");
                    return (false, ex.Message);
                }
            });
        }

        private static void RecordHklmStartupBackup(StartupItem item, bool targetEnabled)
        {
            string kindStr = "String";
            try
            {
                var view = item.Use32BitView ? RegistryView.Registry32 : RegistryView.Registry64;
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = hklm.OpenSubKey(item.IsEnabled ? RunRegistryKey : DisabledRunKey, false);
                if (key?.GetValue(item.Name) != null)
                    kindStr = key.GetValueKind(item.Name).ToString();
            }
            catch { }

            lock (BackupLock)
            {
                string path = VeloceDataPaths.GetManagementBackupPath("startup.json");
                var records = AtomicFileStore.ReadJsonOrDefault<List<StartupBackupRecord>>(path) ?? new List<StartupBackupRecord>();
                records.RemoveAll(r =>
                    string.Equals(r.Name, item.Name, StringComparison.OrdinalIgnoreCase) &&
                    r.Use32BitView == item.Use32BitView);
                records.Add(new StartupBackupRecord
                {
                    Name = item.Name,
                    Location = item.Location,
                    Use32BitView = item.Use32BitView,
                    OriginalValueKind = kindStr,
                    OriginalValue = item.Command,
                    TargetEnabled = targetEnabled,
                    IsPendingOrApplied = true,
                    ChangedAtUtc = DateTime.UtcNow
                });
                AtomicFileStore.WriteJsonAtomic(path, records);
            }
        }

        private static void MarkHklmStartupCompleted(StartupItem item)
        {
            lock (BackupLock)
            {
                string path = VeloceDataPaths.GetManagementBackupPath("startup.json");
                var records = AtomicFileStore.ReadJsonOrDefault<List<StartupBackupRecord>>(path) ?? new List<StartupBackupRecord>();
                var match = records.FirstOrDefault(r =>
                    string.Equals(r.Name, item.Name, StringComparison.OrdinalIgnoreCase) &&
                    r.Use32BitView == item.Use32BitView);
                if (match == null) return;
                match.IsPendingOrApplied = false;
                AtomicFileStore.WriteJsonAtomic(path, records);
            }
        }

        private static bool TryResolveContainedFile(string candidatePath, string expectedDirectory, out string fullPath, out string fileName)
        {
            fullPath = string.Empty;
            fileName = string.Empty;
            if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(expectedDirectory))
                return false;

            try
            {
                string fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expectedDirectory)) + Path.DirectorySeparatorChar;
                string resolved = Path.GetFullPath(candidatePath);
                if (!resolved.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (!File.Exists(resolved))
                    return false;
                if ((File.GetAttributes(resolved) & FileAttributes.ReparsePoint) != 0)
                    return false;

                fileName = Path.GetFileName(resolved);
                if (string.IsNullOrWhiteSpace(fileName))
                    return false;
                fullPath = resolved;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string EstimateImpact(string name)
        {
            if (name.Contains("Steam", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Discord", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Epic", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Riot", StringComparison.OrdinalIgnoreCase))
                return "High Impact";

            if (name.Contains("Audio", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Sound", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
                return "Low Impact";

            return "Medium Impact";
        }
    }
}
