using Veloce.Core.Metadata;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;
using Veloce.Core.Logging;
using Veloce.Core.Localization;

namespace Veloce.Management
{
    public class StartupItem : Veloce.Core.Models.ObservableItem
    {
        public string Name { get; set; } = string.Empty;
        public string Command { get; set; } = string.Empty;
        public string Location { get; set; } = string.Empty;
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
        /// <summary>Description/publisher Windows provides for this item (null when unavailable).</summary>
        public SystemItemInfo? SystemInfo { get; set; }

    }

    public class StartupManager
    {
        private const string RunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string DisabledRunKey = @"Software\Veloce\DisabledStartup";
        private static readonly string DisabledFolder = Veloce.Core.AppPaths.DisabledStartupDirectory;

        public StartupManager()
        {
            try
            {
                if (!Directory.Exists(DisabledFolder))
                {
                    Directory.CreateDirectory(DisabledFolder);
                }
            }
            catch { }
        }

        /// <summary>
        /// Refills the language-dependent description texts of an already scanned startup item with the
        /// current UI language. Classification (risk, protection, recommendation code) is untouched.
        /// </summary>
        public static void ApplyLocalizedTexts(StartupItem item)
        {
            var exp = ExplanationMetadataRepository.GetStartupExplanation(item.Name, null, item.SystemInfo);
            item.Publisher = exp.Publisher;
            item.RoleDescription = exp.RoleDescription;
            item.ImpactDescription = exp.ImpactDescription;
            item.RecommendationText = exp.RecommendationText;
            item.RiskText = exp.RiskText;
            item.NotifyAllChanged();
        }

        public Task<List<StartupItem>> GetStartupItemsAsync()
        {
            return Task.Run(() =>
            {
                var list = new List<StartupItem>();

                // 1. HKCU Run (Active)
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, false);
                    if (key != null)
                    {
                        foreach (var name in key.GetValueNames())
                        {
                            var exp = ExplanationMetadataRepository.GetStartupExplanation(name);
                            list.Add(new StartupItem
                            {
                                Name = name,
                                Command = key.GetValue(name)?.ToString() ?? "",
                                Location = "Registry (User)",
                                IsEnabled = true,
                                Impact = EstimateImpact(name),
                                Publisher = exp.Publisher,
                                RoleDescription = exp.RoleDescription,
                                ImpactDescription = exp.ImpactDescription,
                                RecommendationText = exp.RecommendationText,
                                RiskText = exp.RiskText,
                                RiskLevel = exp.RiskLevel,
                                RecommendationCode = exp.RecommendationCode,
                                IsProtected = exp.IsProtected
                            });
                        }
                    }
                }
                catch { }

                // 2. HKCU Disabled Run (Inactive)
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(DisabledRunKey, false);
                    if (key != null)
                    {
                        foreach (var name in key.GetValueNames())
                        {
                            var exp = ExplanationMetadataRepository.GetStartupExplanation(name);
                            list.Add(new StartupItem
                            {
                                Name = name,
                                Command = key.GetValue(name)?.ToString() ?? "",
                                Location = "Registry (User)",
                                IsEnabled = false,
                                Impact = EstimateImpact(name),
                                Publisher = exp.Publisher,
                                RoleDescription = exp.RoleDescription,
                                ImpactDescription = exp.ImpactDescription,
                                RecommendationText = exp.RecommendationText,
                                RiskText = exp.RiskText,
                                RiskLevel = exp.RiskLevel,
                                RecommendationCode = exp.RecommendationCode,
                                IsProtected = exp.IsProtected
                            });
                        }
                    }
                }
                catch { }

                // 3. HKLM Run (Active - System)
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(RunRegistryKey, false);
                    if (key != null)
                    {
                        foreach (var name in key.GetValueNames())
                        {
                            var exp = ExplanationMetadataRepository.GetStartupExplanation(name);
                            list.Add(new StartupItem
                            {
                                Name = name,
                                Command = key.GetValue(name)?.ToString() ?? "",
                                Location = "Registry (System)",
                                IsEnabled = true,
                                Impact = EstimateImpact(name),
                                Publisher = exp.Publisher,
                                RoleDescription = exp.RoleDescription,
                                ImpactDescription = exp.ImpactDescription,
                                RecommendationText = exp.RecommendationText,
                                RiskText = exp.RiskText,
                                RiskLevel = exp.RiskLevel,
                                RecommendationCode = exp.RecommendationCode,
                                IsProtected = exp.IsProtected
                            });
                        }
                    }
                }
                catch { }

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
                            list.Add(new StartupItem
                            {
                                Name = n,
                                Command = file,
                                Location = "Startup Folder",
                                IsEnabled = true,
                                Impact = EstimateImpact(n),
                                Publisher = exp.Publisher,
                                RoleDescription = exp.RoleDescription,
                                ImpactDescription = exp.ImpactDescription,
                                RecommendationText = exp.RecommendationText,
                                RiskText = exp.RiskText,
                                RiskLevel = exp.RiskLevel,
                                RecommendationCode = exp.RecommendationCode,
                                IsProtected = exp.IsProtected
                            });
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
                            list.Add(new StartupItem
                            {
                                Name = n,
                                Command = file,
                                Location = "Startup Folder",
                                IsEnabled = false,
                                Impact = EstimateImpact(n),
                                Publisher = exp.Publisher,
                                RoleDescription = exp.RoleDescription,
                                ImpactDescription = exp.ImpactDescription,
                                RecommendationText = exp.RecommendationText,
                                RiskText = exp.RiskText,
                                RiskLevel = exp.RiskLevel,
                                RecommendationCode = exp.RecommendationCode,
                                IsProtected = exp.IsProtected
                            });
                        }
                    }
                }
                catch { }

                // File description and company of each startup program's executable.
                foreach (var item in list)
                {
                    item.SystemInfo = SystemDescriptionProvider.GetExecutableInfo(item.Command);
                    ApplyLocalizedTexts(item);
                }

                return list;
            });
        }

        public async Task<(bool Success, string Message)> ToggleStartupItemAsync(StartupItem item)
        {
            bool isKr = LocalizationManager.Instance.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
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

                            string val = runKey?.GetValue(item.Name)?.ToString() ?? item.Command;
                            disabledKey.SetValue(item.Name, val);
                            runKey?.DeleteValue(item.Name, false);

                            item.IsEnabled = false;
                            Logger.Info($"Disabled startup registry item: {item.Name}", "StartupManager");
                            return (true, isKr ? $"시작 프로그램 '{item.Name}'이(가) 비활성화되었습니다." : $"Disabled startup item '{item.Name}'");
                        }
                        else
                        {
                            using var runKey = Registry.CurrentUser.CreateSubKey(RunRegistryKey);
                            using var disabledKey = Registry.CurrentUser.OpenSubKey(DisabledRunKey, true);

                            string val = disabledKey?.GetValue(item.Name)?.ToString() ?? item.Command;
                            runKey.SetValue(item.Name, val);
                            disabledKey?.DeleteValue(item.Name, false);

                            item.IsEnabled = true;
                            Logger.Info($"Enabled startup registry item: {item.Name}", "StartupManager");
                            return (true, isKr ? $"시작 프로그램 '{item.Name}'이(가) 활성화되었습니다." : $"Enabled startup item '{item.Name}'");
                        }
                    }
                    else if (item.Location == "Startup Folder")
                    {
                        string startupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                        if (item.IsEnabled)
                        {
                            string src = item.Command;
                            string fileName = Path.GetFileName(src);
                            string dst = Path.Combine(DisabledFolder, fileName);

                            if (File.Exists(src))
                            {
                                File.Move(src, dst, true);
                                item.Command = dst;
                                item.IsEnabled = false;
                                Logger.Info($"Moved startup shortcut to disabled storage: {fileName}", "StartupManager");
                                return (true, isKr ? $"시작 폴더 항목 '{item.Name}'이(가) 비활성화되었습니다." : $"Disabled startup folder item '{item.Name}'");
                            }
                        }
                        else
                        {
                            string src = item.Command;
                            string fileName = Path.GetFileName(src);
                            string dst = Path.Combine(startupFolder, fileName);

                            if (File.Exists(src))
                            {
                                File.Move(src, dst, true);
                                item.Command = dst;
                                item.IsEnabled = true;
                                Logger.Info($"Restored startup shortcut: {fileName}", "StartupManager");
                                return (true, isKr ? $"시작 폴더 항목 '{item.Name}'이(가) 활성화되었습니다." : $"Enabled startup folder item '{item.Name}'");
                            }
                        }
                    }

                    return (false, isKr ? "시스템 전체(HKLM) 시작 프로그램 수정은 관리자 권한 설정이 필요합니다." : "Modification of system-wide HKLM startup items requires manual Administrator configuration");
                }
                catch (Exception ex)
                {
                    Logger.Error($"Error toggling startup item {item.Name}: {ex.Message}", "StartupManager");
                    return (false, ex.Message);
                }
            });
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
