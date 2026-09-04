using System;
using Veloce.Core.Localization;
using Xunit;

namespace Veloce.Tests
{
    public class LocalizationTests : IsolatedTest
    {
        [Fact]
        public void LocalizationManager_KoreanDictionary_ContainsAllCriticalKeys()
        {
            var loc = LocalizationManager.Instance;
            loc.CurrentLanguage = "ko-KR";

            string[] requiredKeys = new[]
            {
                "App_Title", "Nav_Dashboard", "Nav_Boost", "Nav_Games", "Nav_Optimizer",
                "Nav_Cleaner", "Nav_Debloat", "Nav_Services", "Nav_Security", "Nav_Startup",
                "Nav_Snapshots", "Nav_Logs", "Nav_Settings",
                "State_Idle", "State_Detecting", "State_Boosting", "State_BoostActive",
                "State_Restoring", "State_Restored", "State_Error", "State_RecoveryRequired",
                "Dash_BoostNow", "Dash_CleanStorage", "Dash_RestoreBaseline",
                "Dash_CpuUsage", "Dash_RamUsage", "Dash_GpuUsage",
                "Clean_ScanBtn", "Clean_CleanBtn", "Clean_ProtectedTitle",
                "Debloat_ScanBtn", "Debloat_RemoveBtn", "Debloat_KeepBadge",
                "Svc_ScanBtn", "Svc_ProtectedBadge",
                "Sec_ScanBtn", "Sec_UninstallBtn",
                "Startup_ScanBtn", "Startup_Toggle",
                "Snap_RestoreBtn", "Snap_RestoreAllBtn",
                "Logs_RefreshBtn", "Logs_ClearBtn", "Logs_ExportBtn",
                "Set_Language", "Set_AutoBoost", "Set_AutoRestore", "Set_SaveBtn"
            };

            foreach (var key in requiredKeys)
            {
                string val = loc.GetString(key);
                Assert.False(string.IsNullOrWhiteSpace(val), $"Key '{key}' was not found or empty in ko-KR dictionary.");
                Assert.NotEqual(key, val); // Verify it did not return fallback key name
            }
        }

        [Fact]
        public void LocalizationManager_EnglishDictionary_ContainsAllCriticalKeys()
        {
            var loc = LocalizationManager.Instance;
            loc.CurrentLanguage = "en-US";

            string[] requiredKeys = new[]
            {
                "App_Title", "Nav_Dashboard", "Nav_Boost", "Nav_Games", "Nav_Optimizer",
                "Nav_Cleaner", "Nav_Debloat", "Nav_Services", "Nav_Security", "Nav_Startup",
                "Nav_Snapshots", "Nav_Logs", "Nav_Settings",
                "Dash_BoostNow", "Dash_CleanStorage", "Dash_RestoreBaseline"
            };

            foreach (var key in requiredKeys)
            {
                string val = loc.GetString(key);
                Assert.False(string.IsNullOrWhiteSpace(val), $"Key '{key}' was not found or empty in en-US dictionary.");
                Assert.NotEqual(key, val);
            }
        }

        [Fact]
        public void LocalizationManager_LanguageSwitch_FiresEvent()
        {
            var loc = LocalizationManager.Instance;
            bool eventFired = false;
            loc.LanguageChanged += () => eventFired = true;

            loc.CurrentLanguage = "en-US";
            loc.CurrentLanguage = "ko-KR";

            Assert.True(eventFired);
            Assert.Equal("ko-KR", loc.CurrentLanguage);
        }
    }
}
