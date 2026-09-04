using System;
using System.Threading.Tasks;
using Veloce.App.Converters;
using Veloce.App.ViewModels;
using Veloce.Core.Models;
using Veloce.Management;
using Xunit;

namespace Veloce.Tests
{
    public class ServiceViewStaticResourceTests : IsolatedTest
    {
        [Fact]
        public void InverseBoolConverter_InvertsCorrectly()
        {
            var converter = new InverseBoolConverter();
            Assert.Equal(false, converter.Convert(true, typeof(bool), null, null!));
            Assert.Equal(true, converter.Convert(false, typeof(bool), null, null!));
        }
    }

    public class ServiceDrawerTests : IsolatedTest
    {
        [Fact]
        public void OpenItemDrawer_WithServiceItem_PopulatesCorrectly()
        {
            var vm = CreateViewModel();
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
            var vm = CreateViewModel();
            vm.OpenItemDrawer(null);
            Assert.False(vm.IsDrawerOpen);
        }
    }

    public class ServiceErrorSuppressionTests : IsolatedTest
    {
        [Fact]
        public async Task ServiceManager_GetAllServicesAsync_DoesNotThrow()
        {
            var mgr = TestInventory.Services();
            var result = await mgr.GetAllServicesAsync();
            Assert.NotNull(result);
            Assert.NotEmpty(result);
            Assert.Equal("RpcSs", Assert.Single(result).ServiceName);
            Assert.True(result[0].IsProtected);
        }
    }
}
