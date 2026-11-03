using System;
using System.Threading.Tasks;
using System.Windows;
using Xunit;

namespace Veloce.Tests
{
    public class WpfTestHostTests
    {
        [Fact]
        public async Task ApplicationDispatcher_StaysResponsive_AfterXamlTests()
        {
            // Creates the test Application (and its resources) the same way the XAML tests do.
            new StartupXamlTests().AppResources_LoadSuccessfully();

            // MainViewModel.RunOnUI calls Dispatcher.Invoke from background threads. If the dispatcher
            // thread has died this blocks forever, which is what hung the whole test run.
            var invoke = Task.Run(() => Application.Current.Dispatcher.Invoke(() => 42));
            var finished = await Task.WhenAny(invoke, Task.Delay(TimeSpan.FromSeconds(10)));

            Assert.True(finished == invoke,
                "Application.Current.Dispatcher did not process a cross-thread Invoke (its thread is not pumping).");
            Assert.Equal(42, await invoke);
        }
    }
}
