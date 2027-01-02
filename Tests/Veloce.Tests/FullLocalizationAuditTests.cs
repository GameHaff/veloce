using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Veloce.Cleaner;
using Veloce.Core.Localization;
using Veloce.Core.Metadata;
using Veloce.Core.Models;
using Veloce.Management;
using Veloce.Optimization.Optimizers;
using Xunit;

namespace Veloce.Tests
{
    public class FullLocalizationAuditTests
    {
        private static readonly HashSet<string> AllowedTechnicalTerms = new(StringComparer.OrdinalIgnoreCase)
        {
            "Veloce", "Windows", "Microsoft", "NVIDIA", "AMD", "Intel", "Steam", "Epic", "Games", "Riot",
            "Nexon", "Blizzard", "EA", "HAGS", "HPET", "BCD", "AppX", "EXE", "CPU", "GPU", "RAM", "VRAM",
            "PresentMon", "ETW", "WMI", "PDH", "Registry", "API", "DWM", "UWP", "DirectX", "SSD", "NVMe", "Win+G", "FPS", "I/O",
            "P2P", "NAT", "FGrid", "AhnLab", "Safe", "Transaction", "TouchEn", "nxKey", "Veraport",
            "AnySign4PC", "Spot", "PotPlayer", "VLC", "Groove", "Clipchamp", "Spotify", "PC", "OS", "DVR",
            "MHz", "GB", "MB", "KB", "B", "ms", "0.5ms", "ASTx64", "NosApp", "TouchEn_nxKey", "Veraport20",
            "natsvc", "fgridsvc", "uninst.exe", "UnInstall.exe", "unins000.exe", "cmd", "Store", "Game", "Pass",
            "Bar", "Phone", "Link", "Movies", "TV", "News", "MSN", "Weather", "Get", "Help", "Hub", "Calculator",
            "Terminal", "Core", "Parking", "High", "Performance", "Balanced", "Power", "Saver", "Ultimate",
            "RealTime", "Normal", "AboveNormal", "Low", "Medium", "English", "Korean", "Dark", "Light", "System",
            "Mode", "Active", "Running", "Stopped", "Starting", "Stopping", "Paused", "Disabled", "Enabled", "Automatic", "Manual",
            "Nagle", "SuperFetch", "RPC", "ADVANCED", "EXPERIMENTAL", "SAFE",
            "Xbox", "DNS", "DoH", "VBS", "HVCI", "EcoQoS", "Copilot", "Recall", "Widgets", "UAC", "ARM64",
            "JSON", "AI", "Paint", "Flip", "Cloudflare", "Google", "Quad9", "Quad", "DHCP", "SwapEffectUpgradeEnable",
            "Vanguard", "FACEIT", "Javelin", "TPM", "LOCALAPPDATA", "CrashDumps", "on", "Update", "ARM",
            "PowerShell", "Log", "Users", "DXGI", "Vulkan"
        };

        [Fact]
        public void Localization_Dictionaries_AreSymmetrical()
        {
            var loc = LocalizationManager.Instance;
            var field = typeof(LocalizationManager).GetField("_strings", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);

            var strings = field.GetValue(loc) as Dictionary<string, Dictionary<string, string>>;
            Assert.NotNull(strings);

            Assert.True(strings.ContainsKey("ko-KR"));
            Assert.True(strings.ContainsKey("en-US"));

            var koDict = strings["ko-KR"];
            var enDict = strings["en-US"];

            var missingInEn = koDict.Keys.Where(k => !enDict.ContainsKey(k)).ToList();
            var missingInKo = enDict.Keys.Where(k => !koDict.ContainsKey(k)).ToList();

            Assert.Empty(missingInEn);
            Assert.Empty(missingInKo);
        }

        [Fact]
        public void Localization_KoreanMode_HasZeroUnexpectedEnglishSentences()
        {
            var loc = LocalizationManager.Instance;
            var field = typeof(LocalizationManager).GetField("_strings", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);

            var strings = field.GetValue(loc) as Dictionary<string, Dictionary<string, string>>;
            Assert.NotNull(strings);

            var koDict = strings["ko-KR"];
            var englishWordRegex = new Regex(@"[A-Za-z]{2,}");

            var violations = new List<string>();

            foreach (var kvp in koDict)
            {
                string key = kvp.Key;
                string val = kvp.Value;

                // Check words in Korean translation
                var matches = englishWordRegex.Matches(val);
                foreach (Match m in matches)
                {
                    string word = m.Value;
                    if (!AllowedTechnicalTerms.Contains(word))
                    {
                        violations.Add($"Key '{key}' has unapproved English word '{word}' in value '{val}'");
                    }
                }
            }

            Assert.Empty(violations);
        }

        [Fact]
        public void Localization_EnglishMode_HasZeroKoreanCharacters()
        {
            var loc = LocalizationManager.Instance;
            var field = typeof(LocalizationManager).GetField("_strings", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);

            var strings = field.GetValue(loc) as Dictionary<string, Dictionary<string, string>>;
            Assert.NotNull(strings);

            var enDict = strings["en-US"];
            var koreanCharRegex = new Regex(@"[가-힣]");

            var violations = new List<string>();

            foreach (var kvp in enDict)
            {
                string key = kvp.Key;
                string val = kvp.Value;

                if (koreanCharRegex.IsMatch(val))
                {
                    violations.Add($"Key '{key}' contains Korean characters in en-US value '{val}'");
                }
            }

            Assert.Empty(violations);
        }

        [Fact]
        public void ExplanationMetadataRepository_ReturnsBothKoreanAndEnglishCorrectly()
        {
            string[] debloatSamples = { "Microsoft.XboxApp", "Microsoft.GamingApp", "Microsoft.WindowsCalculator" };
            string[] serviceSamples = { "DiagTrack", "Spooler", "RpcSs" };
            string[] startupSamples = { "Discord", "Steam" };
            string[] securitySamples = { "AhnLab Safe Transaction", "NAT Service" };

            // 1. Test Korean
            foreach (var pkg in debloatSamples)
            {
                var exp = ExplanationMetadataRepository.GetDebloatExplanation(pkg, "ko-KR");
                Assert.False(string.IsNullOrWhiteSpace(exp.RoleDescription));
                Assert.False(string.IsNullOrWhiteSpace(exp.ImpactDescription));
                Assert.False(string.IsNullOrWhiteSpace(exp.RecommendationText));
            }

            foreach (var svc in serviceSamples)
            {
                var exp = ExplanationMetadataRepository.GetServiceExplanation(svc, "ko-KR");
                Assert.False(string.IsNullOrWhiteSpace(exp.RoleDescription));
                Assert.False(string.IsNullOrWhiteSpace(exp.ImpactDescription));
                Assert.False(string.IsNullOrWhiteSpace(exp.RecommendationText));
            }

            // 2. Test English
            foreach (var pkg in debloatSamples)
            {
                var exp = ExplanationMetadataRepository.GetDebloatExplanation(pkg, "en-US");
                Assert.False(string.IsNullOrWhiteSpace(exp.RoleDescription));
                Assert.False(string.IsNullOrWhiteSpace(exp.ImpactDescription));
                Assert.False(string.IsNullOrWhiteSpace(exp.RecommendationText));
            }

            foreach (var svc in serviceSamples)
            {
                var exp = ExplanationMetadataRepository.GetServiceExplanation(svc, "en-US");
                Assert.False(string.IsNullOrWhiteSpace(exp.RoleDescription));
                Assert.False(string.IsNullOrWhiteSpace(exp.ImpactDescription));
                Assert.False(string.IsNullOrWhiteSpace(exp.RecommendationText));
            }
        }

        [Fact]
        public void ItemModels_DisplayProperties_LocalizeDynamically()
        {
            var loc = LocalizationManager.Instance;

            // 1. WindowsServiceItem
            var svc = new WindowsServiceItem { Status = "Running", StartType = "Automatic" };
            loc.CurrentLanguage = "ko-KR";
            Assert.Equal("실행 중", svc.StatusDisplay);
            Assert.Equal("자동", svc.StartTypeDisplay);

            loc.CurrentLanguage = "en-US";
            Assert.Equal("Running", svc.StatusDisplay);
            Assert.Equal("Automatic", svc.StartTypeDisplay);

            // 2. StartupItem
            var st = new StartupItem { IsEnabled = true, Location = "Registry (User)", Impact = "High Impact" };
            loc.CurrentLanguage = "ko-KR";
            Assert.Equal("활성화", st.StatusDisplay);
            Assert.Equal("레지스트리 (사용자)", st.LocationDisplay);
            Assert.Equal("높음", st.ImpactDisplay);

            loc.CurrentLanguage = "en-US";
            Assert.Equal("Enabled", st.StatusDisplay);
            Assert.Equal("Registry (User)", st.LocationDisplay);
            Assert.Equal("High", st.ImpactDisplay);

            // 3. GameProfile
            var gp = new GameProfile { Priority = ProcessPriorityLevel.High, DiscoverySource = "AutoDiscovered", Launcher = "Steam" };
            loc.CurrentLanguage = "ko-KR";
            Assert.Equal("높음", gp.PriorityDisplay);
            Assert.Contains("자동 검색됨", gp.DiscoveryBadge);

            loc.CurrentLanguage = "en-US";
            Assert.Equal("High", gp.PriorityDisplay);
            Assert.Contains("AUTO DISCOVERED", gp.DiscoveryBadge);

            // 4. OptimizationResult
            var res = new OptimizationResult { Status = OptimizerStatus.Success };
            loc.CurrentLanguage = "ko-KR";
            Assert.Equal("적용 완료", res.StatusDisplay);

            loc.CurrentLanguage = "en-US";
            Assert.Equal("Success", res.StatusDisplay);

            loc.CurrentLanguage = "ko-KR";
        }

        [Fact]
        public void Optimizers_NameAndDescription_AreLocalized()
        {
            var loc = LocalizationManager.Instance;
            var coreParking = new CoreParkingOptimizer();
            var timerRes = new TimerResolutionOptimizer();
            var hags = new HagsOptimizer();

            loc.CurrentLanguage = "ko-KR";
            Assert.Contains("CPU 코어 파킹", coreParking.Name);
            Assert.False(string.IsNullOrWhiteSpace(coreParking.Description));
            Assert.Contains("타이머 해상도", timerRes.Name);
            Assert.Contains("하드웨어 가속", hags.Name);

            loc.CurrentLanguage = "en-US";
            Assert.Contains("CPU Core Parking", coreParking.Name);
            Assert.False(string.IsNullOrWhiteSpace(coreParking.Description));
            Assert.Contains("Timer Resolution", timerRes.Name);
            Assert.Contains("Hardware-Accelerated", hags.Name);

            var newModules = new (string Id, Func<string> Name, Func<string> Desc)[]
            {
                ("GameDvr", () => new GameDvrOptimizer().Name, () => new GameDvrOptimizer().Description),
                ("WindowedGameFlip", () => new WindowedGameFlipOptimizer().Name, () => new WindowedGameFlipOptimizer().Description),
                ("MouseAcceleration", () => new MouseAccelerationOptimizer().Name, () => new MouseAccelerationOptimizer().Description),
                ("ProcessEcoQos", () => new ProcessEcoQosOptimizer().Name, () => new ProcessEcoQosOptimizer().Description),
                ("WindowsCopilot", () => new WindowsCopilotOptimizer().Name, () => new WindowsCopilotOptimizer().Description),
                ("WindowsRecall", () => new WindowsRecallOptimizer().Name, () => new WindowsRecallOptimizer().Description),
                ("WindowsWidgets", () => new WindowsWidgetsOptimizer().Name, () => new WindowsWidgetsOptimizer().Description),
                ("BuiltInAppAi", () => new BuiltInAppAiOptimizer().Name, () => new BuiltInAppAiOptimizer().Description),
                ("WindowsUpdateDriverPolicy", () => new WindowsUpdateDriverPolicyOptimizer().Name, () => new WindowsUpdateDriverPolicyOptimizer().Description),
                ("WindowsUpdateNoAutoReboot", () => new WindowsUpdateNoAutoRebootOptimizer().Name, () => new WindowsUpdateNoAutoRebootOptimizer().Description),
                ("OsTelemetryPolicy", () => new OsTelemetryPolicyOptimizer().Name, () => new OsTelemetryPolicyOptimizer().Description),
                ("NvidiaTelemetry", () => new NvidiaTelemetryOptimizer().Name, () => new NvidiaTelemetryOptimizer().Description),
                ("NetworkDns", () => new NetworkDnsOptimizer().Name, () => new NetworkDnsOptimizer().Description),
                ("VbsHvci", () => new VbsHvciQueryAudit().Name, () => new VbsHvciQueryAudit().Description)
            };

            foreach (var mod in newModules)
            {
                loc.CurrentLanguage = "ko-KR";
                string koName = mod.Name();
                string koDesc = mod.Desc();
                Assert.False(string.IsNullOrWhiteSpace(koName), $"{mod.Id} ko-KR Name empty");
                Assert.False(string.IsNullOrWhiteSpace(koDesc), $"{mod.Id} ko-KR Desc empty");
                Assert.DoesNotContain("Opt_", koName);

                loc.CurrentLanguage = "en-US";
                string enName = mod.Name();
                string enDesc = mod.Desc();
                Assert.False(string.IsNullOrWhiteSpace(enName), $"{mod.Id} en-US Name empty");
                Assert.False(string.IsNullOrWhiteSpace(enDesc), $"{mod.Id} en-US Desc empty");
                Assert.DoesNotContain("Opt_", enName);
                Assert.NotEqual(koName, enName);
            }

            loc.CurrentLanguage = "ko-KR";
        }
    }
}
