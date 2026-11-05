using System;
using System.Threading.Tasks;
using Veloce.App.Converters;
using Veloce.App.ViewModels;
using Veloce.Core.Models;
using Veloce.Management;
using Xunit;

namespace Veloce.Tests
{
    public class ServiceViewStaticResourceTests
    {
        [Fact]
        public void InverseBoolConverter_InvertsCorrectly()
        {
            var converter = new InverseBoolConverter();
            Assert.Equal(false, converter.Convert(true, typeof(bool), null!, null!));
            Assert.Equal(true, converter.Convert(false, typeof(bool), null!, null!));
        }
    }

    public class ServiceDrawerTests
    {
        [Fact]
        public void OpenItemDrawer_WithServiceItem_PopulatesCorrectly()
        {
            var vm = WpfTestHost.CreateSafeMainViewModel();
            var service = new WindowsServiceItem
            {
                ServiceName = "WSearch",
                DisplayName = "Windows Search",
                Status = "Running",
                StartType = "Automatic",
                RiskLevel = ServiceRiskLevel.LowRisk
            };

            vm.OpenItemDrawer(service);

            Assert.True(vm.IsDrawerOpen);
            Assert.NotNull(vm.SelectedDrawerItem);
            Assert.Equal("Windows Search", vm.SelectedDrawerItem.DisplayName);
            Assert.False(string.IsNullOrEmpty(vm.SelectedDrawerItem.Category));
            Assert.False(string.IsNullOrEmpty(vm.SelectedDrawerItem.RoleDescription));
        }

        /// <summary>
        /// The drawer must say where the description came from. It used to show only start type and
        /// status for services, so a Windows-provided description had no source (Windows UI check B3).
        /// </summary>
        [Fact]
        public void OpenItemDrawer_ShowsWindowsSource_ForWindowsProvidedDescriptions()
        {
            var loc = Veloce.Core.Localization.LocalizationManager.Instance;
            loc.CurrentLanguage = "ko-KR";
            var vm = WpfTestHost.CreateSafeMainViewModel();
            var system = new Veloce.Core.Metadata.SystemItemInfo("Windows가 제공한 설명", "Vendor");

            var service = new WindowsServiceItem { ServiceName = "VeloceTestUnknownService", DisplayName = "Test", Status = "Stopped", StartType = "Manual", SystemInfo = system };
            ServiceManager.ApplyLocalizedTexts(service);
            vm.OpenItemDrawer(service);
            Assert.Equal("Windows가 제공한 설명", vm.SelectedDrawerItem!.RoleDescription);
            Assert.Contains("Windows 제공 설명", vm.SelectedDrawerItem.SourceInfo);
            Assert.Contains("시작 유형", vm.SelectedDrawerItem.SourceInfo);
            // The service's company, not a fixed "Microsoft Windows" (Windows UI check B3-b).
            Assert.Equal("Vendor", vm.SelectedDrawerItem.Publisher);

            // A vendor service without a Description: text from its binary, source says so.
            var vendor = new WindowsServiceItem { ServiceName = "VeloceTestVendorService", DisplayName = "Vendor", Status = "Running", StartType = "Automatic",
                SystemInfo = new Veloce.Core.Metadata.SystemItemInfo("Acer Care Center Software Component", "Acer Incorporated", FromFileInfo: true) };
            ServiceManager.ApplyLocalizedTexts(vendor);
            vm.OpenItemDrawer(vendor);
            Assert.Equal("Acer Incorporated", vm.SelectedDrawerItem!.Publisher);
            Assert.Contains("실행 파일 정보", vm.SelectedDrawerItem.SourceInfo);

            var startup = new StartupItem { Name = "VeloceTestUnknownStartup", Command = "C:\\x.exe", Location = "Startup Folder", SystemInfo = system };
            StartupManager.ApplyLocalizedTexts(startup);
            vm.OpenItemDrawer(startup);
            Assert.Contains("Windows 제공 설명", vm.SelectedDrawerItem!.SourceInfo);

            var package = new AppxPackageItem { Name = "Veloce.TestUnknownPackage", SystemInfo = system };
            DebloatManager.ApplyLocalizedTexts(package);
            vm.OpenItemDrawer(package);
            Assert.Contains("Windows 제공 설명", vm.SelectedDrawerItem!.SourceInfo);
        }

        [Fact]
        public void OpenItemDrawer_WithNullItem_DoesNotCrash()
        {
            var vm = WpfTestHost.CreateSafeMainViewModel();
            vm.OpenItemDrawer(null);
            Assert.False(vm.IsDrawerOpen);
        }
    }

    public class ServiceErrorSuppressionTests
    {
        [Fact]
        public async Task ServiceManager_GetAllServicesAsync_DoesNotThrow()
        {
            var mgr = new ServiceManager();
            var result = await mgr.GetAllServicesAsync();
            Assert.NotNull(result);
            Assert.NotEmpty(result);
        }
    }
}
