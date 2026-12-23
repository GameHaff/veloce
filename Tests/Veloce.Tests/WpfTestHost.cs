using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Veloce.App.Converters;

namespace Veloce.Tests
{
    internal static class WpfTestHost
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
        private static readonly Lazy<Task<Dispatcher>> DispatcherReady = new(Start);

        public static async Task RunAsync(Action action)
        {
            var dispatcher = await DispatcherReady.Value.WaitAsync(Timeout);
            using var timeout = new CancellationTokenSource(Timeout);
            var operation = dispatcher.InvokeAsync(action, DispatcherPriority.Normal, timeout.Token);
            await operation.Task.WaitAsync(Timeout);
        }

        private static Task<Dispatcher> Start()
        {
            var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    // The global Application must keep processing dispatcher requests between tests.
                    var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    AddResources(application.Resources);
                    ready.SetResult(application.Dispatcher);
                    Dispatcher.Run();
                }
                catch (Exception exception)
                {
                    if (!ready.TrySetException(exception))
                        throw;
                }
            }) { IsBackground = true, Name = "WPF test UI" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return ready.Task;
        }

        private static void AddResources(ResourceDictionary resources)
        {
            resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Veloce;component/Themes/Colors.Dark.xaml", UriKind.Absolute)
            });
            resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Veloce;component/Themes/Icons.xaml", UriKind.Absolute)
            });
            resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Veloce;component/Themes/Theme.xaml", UriKind.Absolute)
            });
            resources["BoolToVis"] = new BoolToVisibilityConverter();
            resources["StringToVis"] = new StringToVisibilityConverter();
            resources["StateToColor"] = new StateToColorConverter();
            resources["RiskToColor"] = new RiskToColorConverter();
            resources["BoolToToggleText"] = new BoolToToggleTextConverter();
            resources["CountToVis"] = new CountToVisibilityConverter();
            resources["InvertBool"] = new InverseBoolConverter();
            resources["InverseBool"] = new InverseBoolConverter();
            resources["StatusBgConverter"] = new StatusBgConverter();
            resources["StatusTextConverter"] = new StatusTextConverter();
            resources["StringEquals"] = new StringEqualsConverter();
            resources["MetricSeverity"] = new MetricSeverityConverter();
            resources["LogLevel"] = new LogLevelConverter();
            resources["StripEmoji"] = new StripLeadingEmojiConverter();
        }
    }
}
