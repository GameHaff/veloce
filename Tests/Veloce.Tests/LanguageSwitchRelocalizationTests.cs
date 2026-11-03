using Veloce.Cleaner;
using Veloce.Core.Localization;
using Veloce.Management;
using Xunit;

namespace Veloce.Tests
{
    /// <summary>
    /// Scanned items keep their descriptions as plain strings filled in the language that was active
    /// at scan time. Switching the language must refill them (Windows check found the Services view
    /// still showing "Windows 백그라운드 프로세스입니다." in English mode).
    /// </summary>
    public class LanguageSwitchRelocalizationTests
    {
        private const string UnknownService = "VeloceTestUnknownService";

        [Fact]
        public void ServiceTexts_FollowCurrentLanguage()
        {
            var loc = LocalizationManager.Instance;
            try
            {
                loc.CurrentLanguage = "ko-KR";
                var item = new WindowsServiceItem { ServiceName = UnknownService };
                ServiceManager.ApplyLocalizedTexts(item);
                Assert.Equal("Windows 백그라운드 프로세스입니다.", item.RoleDescription);

                loc.CurrentLanguage = "en-US";
                ServiceManager.ApplyLocalizedTexts(item);
                Assert.Equal("Windows background service process.", item.RoleDescription);
            }
            finally
            {
                loc.CurrentLanguage = "ko-KR";
            }
        }

        [Fact]
        public void CleanerTexts_FollowCurrentLanguage()
        {
            var loc = LocalizationManager.Instance;
            try
            {
                loc.CurrentLanguage = "ko-KR";
                var item = new CleanerCategoryResult { CategoryName = "Recycle Bin" };
                CleanerEngine.ApplyLocalizedTexts(item);
                string korean = item.RoleDescription;

                loc.CurrentLanguage = "en-US";
                CleanerEngine.ApplyLocalizedTexts(item);
                Assert.NotEqual(korean, item.RoleDescription);
                Assert.Equal("Files and folders discarded in the Recycle Bin.", item.RoleDescription);
            }
            finally
            {
                loc.CurrentLanguage = "ko-KR";
            }
        }

        [Fact]
        public void MainViewModel_RelocalizesScannedItems_OnLanguageSwitch()
        {
            var loc = LocalizationManager.Instance;
            try
            {
                WpfTestHost.Run(() =>
                {
                    loc.CurrentLanguage = "ko-KR";
                    var vm = WpfTestHost.CreateSafeMainViewModel();

                    var service = new WindowsServiceItem { ServiceName = UnknownService, DisplayName = UnknownService };
                    ServiceManager.ApplyLocalizedTexts(service);
                    var startup = new StartupItem { Name = "VeloceTestUnknownStartup" };
                    StartupManager.ApplyLocalizedTexts(startup);
                    var module = new DetectedSecurityModule { Name = "VeloceTestUnknownModule" };
                    SecurityScanner.ApplyLocalizedTexts(module);
                    var package = new AppxPackageItem { Name = "Veloce.TestUnknownPackage" };
                    DebloatManager.ApplyLocalizedTexts(package);

                    vm.Services.Add(service);
                    vm.StartupItems.Add(startup);
                    vm.SecurityModules.Add(module);
                    vm.DebloatPackages.Add(package);

                    var before = (service.RoleDescription, startup.Publisher, module.RoleDescription, package.Category);

                    loc.CurrentLanguage = "en-US";

                    Assert.Equal("Windows background service process.", service.RoleDescription);
                    Assert.NotEqual(before.Publisher, startup.Publisher);
                    Assert.NotEqual(before.Item3, module.RoleDescription);
                    Assert.NotEqual(before.Category, package.Category);
                    // The visible (filtered) list holds the same, now English, objects.
                    Assert.Contains(service, vm.FilteredServices);
                });
            }
            finally
            {
                loc.CurrentLanguage = "ko-KR";
            }
        }
    }
}
