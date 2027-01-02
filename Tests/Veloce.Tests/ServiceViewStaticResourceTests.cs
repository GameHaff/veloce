using System;
using System.Globalization;
using System.Threading.Tasks;
using Veloce.App.Converters;
using Veloce.App.ViewModels;
using Veloce.Core.Models;
using Veloce.Core.Snapshot;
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
            Assert.Equal(false, converter.Convert(true, typeof(bool), string.Empty, CultureInfo.InvariantCulture));
            Assert.Equal(true, converter.Convert(false, typeof(bool), string.Empty, CultureInfo.InvariantCulture));
        }
    }

    public class ServiceDrawerTests
    {
        [Fact]
        public void OpenItemDrawer_WithServiceItem_PopulatesCorrectly()
        {
            using var isolation = new TestDataIsolation("service-drawer");
            using var vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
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

        [Fact]
        public void OpenItemDrawer_WithNullItem_DoesNotCrash()
        {
            using var isolation = new TestDataIsolation("service-drawer");
            using var vm = new MainViewModel(new SnapshotEngine(isolation.SnapshotsDirectory), null);
            vm.OpenItemDrawer(null);
            Assert.False(vm.IsDrawerOpen);
        }
    }

    public class ServiceErrorSuppressionTests
    {
        [Fact]
        public async Task ServiceManager_GetAllServicesAsync_DoesNotThrow()
        {
            using var isolation = new TestDataIsolation("service-enum");
            var mgr = new ServiceManager();
            var result = await mgr.GetAllServicesAsync();
            Assert.NotNull(result);
            Assert.NotEmpty(result);
        }
    }
}
