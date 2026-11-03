using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Veloce.App.ViewModels;

namespace Veloce.Tests
{
    /// <summary>
    /// Owns the single WPF <see cref="Application"/> of the test process on one long-lived STA thread
    /// that keeps pumping its dispatcher, the same way the real app's UI thread does.
    ///
    /// The Application must never be created on a short-lived thread: once that thread ends,
    /// <c>Application.Current.Dispatcher</c> has nobody to process work, and every
    /// <c>Dispatcher.Invoke</c> from another thread (MainViewModel.RunOnUI from language changes,
    /// telemetry and game detection callbacks) blocks forever and hangs the test run.
    /// </summary>
    internal static class WpfTestHost
    {
        private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
        private static readonly Lazy<Dispatcher> _dispatcher = new(Start, LazyThreadSafetyMode.ExecutionAndPublication);
        private static readonly ConcurrentQueue<Exception> _dispatcherErrors = new();

        public static Dispatcher Dispatcher => _dispatcher.Value;

        private static Dispatcher Start()
        {
            Dispatcher? dispatcher = null;
            Exception? error = null;
            using var ready = new ManualResetEventSlim();

            var thread = new Thread(() =>
            {
                try
                {
                    if (Application.Current != null)
                        throw new InvalidOperationException("A WPF Application was created outside WpfTestHost.");

                    // Closing a test window must never shut the shared dispatcher down.
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    dispatcher = Dispatcher.CurrentDispatcher;

                    // Deferred WPF work (binding activation, layout) throws on the dispatcher thread, which
                    // would kill the whole test host. Record it and fail the test that queued it instead.
                    dispatcher.UnhandledException += (_, e) =>
                    {
                        _dispatcherErrors.Enqueue(e.Exception);
                        e.Handled = true;
                    };
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                ready.Set();
                if (error == null) Dispatcher.Run();
            });
            thread.Name = "WPF test dispatcher";
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();

            if (error != null) throw new InvalidOperationException("Failed to start the WPF test dispatcher.", error);
            return dispatcher!;
        }

        /// <summary>
        /// Runs <paramref name="action"/> on the WPF dispatcher thread, then lets the dispatcher finish the
        /// work it queued (bindings, layout). Exceptions from either are rethrown on the calling thread and
        /// a timeout fails the test instead of passing silently or hanging the run.
        /// </summary>
        public static void Run(Action action, TimeSpan? timeout = null)
        {
            var limit = timeout ?? DefaultTimeout;
            var operation = Dispatcher.InvokeAsync(action);
            if (operation.Wait(limit) != DispatcherOperationStatus.Completed)
                throw new TimeoutException($"WPF dispatcher action did not complete within {limit.TotalSeconds:0}s.");
            operation.Task.GetAwaiter().GetResult();

            // ContextIdle runs after the data-binding and layout passes queued by the action.
            var drain = Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            if (drain.Wait(limit) != DispatcherOperationStatus.Completed)
                throw new TimeoutException($"WPF dispatcher did not become idle within {limit.TotalSeconds:0}s.");

            if (!_dispatcherErrors.IsEmpty)
            {
                var errors = _dispatcherErrors.ToArray();
                _dispatcherErrors.Clear();
                // Errors are never dropped: one queued by an earlier non-WPF test surfaces here.
                throw new AggregateException("Unhandled exception on the WPF dispatcher thread.", errors);
            }
        }

        /// <summary>
        /// Creates a MainViewModel in safe mode so its background game detection never auto-boosts
        /// (changes the power plan or process priorities of) a game that happens to be running.
        /// </summary>
        public static MainViewModel CreateSafeMainViewModel()
        {
            Veloce.App.App.IsSafeMode = true;
            return new MainViewModel();
        }
    }
}
