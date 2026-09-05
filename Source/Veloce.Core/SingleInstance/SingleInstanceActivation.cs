using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Logging;

namespace Veloce.Core.SingleInstance
{
    public static class SingleInstanceActivation
    {
        public const string ActivateMainWindowMessage = "ActivateMainWindow";
        private const string PipePrefix = "Veloce.GamingSystemOptimizer.Activation.v1";

        public static string GetPipeNameForCurrentSession()
        {
            return $"{PipePrefix}.{Process.GetCurrentProcess().SessionId}";
        }
    }

    public interface IWindowActivationTarget
    {
        bool IsVisible { get; }
        bool IsMinimized { get; }
        void Show();
        void Restore();
        void Activate();
        void BringToForeground();
    }

    public sealed class WindowActivationCoordinator
    {
        private readonly object _sync = new();
        private IWindowActivationTarget? _window;
        private bool _activationPending;

        public Task RequestActivationAsync()
        {
            RequestActivation();
            return Task.CompletedTask;
        }

        public void RequestActivation()
        {
            IWindowActivationTarget? window;
            lock (_sync)
            {
                window = _window;
                if (window == null)
                {
                    _activationPending = true;
                    return;
                }
            }

            Activate(window);
        }

        public void AttachWindow(IWindowActivationTarget window)
        {
            ArgumentNullException.ThrowIfNull(window);

            bool activateNow;
            lock (_sync)
            {
                _window = window;
                activateNow = _activationPending;
                _activationPending = false;
            }

            if (activateNow)
            {
                Activate(window);
            }
        }

        private static void Activate(IWindowActivationTarget window)
        {
            if (!window.IsVisible)
            {
                window.Show();
            }

            if (window.IsMinimized)
            {
                window.Restore();
            }

            window.Activate();
            window.BringToForeground();
        }
    }

    public sealed class SingleInstanceActivationListener : IDisposable
    {
        private const int MaximumMessageBytes = 128;
        private readonly string _pipeName;
        private readonly Func<CancellationToken, Task> _onActivation;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly object _sync = new();
        private NamedPipeServerStream? _activeServer;
        private Task? _listenerTask;
        private ListenerState _state;

        private enum ListenerState
        {
            NotStarted,
            Running,
            Stopping,
            Stopped
        }

        public SingleInstanceActivationListener(string pipeName, Func<Task> onActivation)
            : this(pipeName, _ => onActivation())
        {
        }

        public SingleInstanceActivationListener(string pipeName, Func<CancellationToken, Task> onActivation)
        {
            if (string.IsNullOrWhiteSpace(pipeName)) throw new ArgumentException("A pipe name is required.", nameof(pipeName));
            _pipeName = pipeName;
            _onActivation = onActivation ?? throw new ArgumentNullException(nameof(onActivation));
        }

        public Task Completion
        {
            get
            {
                lock (_sync)
                {
                    return _listenerTask ?? Task.CompletedTask;
                }
            }
        }

        public bool IsRunning
        {
            get
            {
                lock (_sync)
                {
                    return _state == ListenerState.Running;
                }
            }
        }

        public void Start()
        {
            lock (_sync)
            {
                if (_state != ListenerState.NotStarted) return;
                _state = ListenerState.Running;
                _listenerTask = Task.Run(ListenAsync);
            }
        }

        // This method is deliberately non-blocking. WPF shutdown must never wait for a
        // callback that is queued to the same Dispatcher that is ending the application.
        public void RequestStop()
        {
            NamedPipeServerStream? server = null;
            bool disposeCancellation = false;

            lock (_sync)
            {
                if (_state is ListenerState.Stopping or ListenerState.Stopped) return;

                if (_state == ListenerState.NotStarted)
                {
                    _state = ListenerState.Stopped;
                    disposeCancellation = true;
                }
                else
                {
                    _state = ListenerState.Stopping;
                    server = _activeServer;
                }
            }

            _cancellation.Cancel();
            server?.Dispose();

            if (disposeCancellation)
            {
                _cancellation.Dispose();
            }
        }

        public async Task StopAsync()
        {
            RequestStop();
            await Completion.ConfigureAwait(false);
        }

        private async Task ListenAsync()
        {
            try
            {
                while (!_cancellation.IsCancellationRequested)
                {
                    try
                    {
                        using var server = new NamedPipeServerStream(
                            _pipeName,
                            PipeDirection.In,
                            1,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                        lock (_sync)
                        {
                            if (_state != ListenerState.Running) break;
                            _activeServer = server;
                        }

                        try
                        {
                            await server.WaitForConnectionAsync(_cancellation.Token).ConfigureAwait(false);
                            var buffer = new byte[MaximumMessageBytes];
                            int count = await server.ReadAsync(buffer.AsMemory(0, buffer.Length), _cancellation.Token).ConfigureAwait(false);
                            var message = Encoding.UTF8.GetString(buffer, 0, count);

                            if (string.Equals(message, SingleInstanceActivation.ActivateMainWindowMessage, StringComparison.Ordinal))
                            {
                                BeginActivationCallback();
                            }
                            else if (!_cancellation.IsCancellationRequested)
                            {
                                Logger.Warning("Ignored an unknown single-instance activation message.", "SingleInstance");
                            }
                        }
                        finally
                        {
                            lock (_sync)
                            {
                                if (ReferenceEquals(_activeServer, server)) _activeServer = null;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (ObjectDisposedException) when (_cancellation.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (_cancellation.IsCancellationRequested) break;
                        Logger.Warning($"Single-instance listener error: {ex.Message}. Retrying.", "SingleInstance");
                        await Task.Delay(TimeSpan.FromMilliseconds(100), _cancellation.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
            {
                // Expected while stopping.
            }
            finally
            {
                lock (_sync)
                {
                    _activeServer = null;
                    _state = ListenerState.Stopped;
                }
                _cancellation.Dispose();
            }
        }

        private void BeginActivationCallback()
        {
            if (_cancellation.IsCancellationRequested) return;

            try
            {
                Task callback = _onActivation(_cancellation.Token);
                _ = ObserveActivationCallbackAsync(callback);
            }
            catch (Exception ex)
            {
                if (!_cancellation.IsCancellationRequested)
                {
                    Logger.Warning($"Single-instance activation callback failed to start: {ex.Message}", "SingleInstance");
                }
            }
        }

        private async Task ObserveActivationCallbackAsync(Task callback)
        {
            try
            {
                await callback.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
            {
                // Dispatcher shutdown may cancel a queued activation callback.
            }
            catch (Exception ex)
            {
                if (!_cancellation.IsCancellationRequested)
                {
                    Logger.Warning($"Single-instance activation callback failed: {ex.Message}", "SingleInstance");
                }
            }
        }

        public void Dispose()
        {
            RequestStop();
        }
    }

    public static class SingleInstanceActivationClient
    {
        public static Task<bool> TrySendActivationAsync(string pipeName, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            return TrySendMessageAsync(pipeName, SingleInstanceActivation.ActivateMainWindowMessage, timeout, cancellationToken);
        }

        public static bool TrySendActivation(string pipeName, TimeSpan timeout)
        {
            return TrySendActivationAsync(pipeName, timeout).GetAwaiter().GetResult();
        }

        internal static async Task<bool> TrySendMessageAsync(string pipeName, string message, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            using var timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCancellation.CancelAfter(timeout);

            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
                await client.ConnectAsync(timeoutCancellation.Token).ConfigureAwait(false);
                var payload = Encoding.UTF8.GetBytes(message);
                await client.WriteAsync(payload.AsMemory(0, payload.Length), timeoutCancellation.Token).ConfigureAwait(false);
                await client.FlushAsync(timeoutCancellation.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Logger.Warning("Timed out waiting for the primary instance activation listener.", "SingleInstance");
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warning($"Could not send activation request to the primary instance: {ex.Message}", "SingleInstance");
                return false;
            }
        }
    }
}
