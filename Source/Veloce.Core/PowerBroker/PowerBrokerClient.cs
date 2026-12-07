using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Storage;

namespace Veloce.Core.PowerBroker
{
    /// <summary>
    /// Unelevated client for sending validated single or batched requests to Veloce.PowerBroker.exe
    /// so multiple admin-required operations trigger only a single UAC prompt.
    /// </summary>
    public sealed class PowerBrokerClient
    {
        public const string BrokerFileName = "Veloce.PowerBroker.exe";
        private static readonly TimeSpan BrokerTimeout = TimeSpan.FromMinutes(5);

        private readonly Func<string> _dataDirectoryResolver;
        private readonly string _brokerPath;
        private readonly Func<bool> _isElevated;
        private readonly Func<string> _requesterSid;
        private readonly Func<string, string, int>? _runBrokerOverride;

        public PowerBrokerClient()
            : this(
                () => VeloceDataPaths.GetBaseDirectory(),
                Path.Combine(AppContext.BaseDirectory, BrokerFileName),
                null,
                null,
                null)
        {
        }

        internal PowerBrokerClient(
            Func<string> dataDirectoryResolver,
            string brokerPath,
            Func<bool>? isElevated,
            Func<string>? requesterSid,
            Func<string, string, int>? runBroker)
        {
            _dataDirectoryResolver = dataDirectoryResolver;
            _brokerPath = brokerPath;
            _isElevated = isElevated ?? DefaultIsElevated;
            _requesterSid = requesterSid ?? DefaultRequesterSid;
            _runBrokerOverride = runBroker;
        }

        public static bool IsElevated() => DefaultIsElevated();

        public static bool IsBrokerAvailable() =>
            File.Exists(Path.Combine(AppContext.BaseDirectory, BrokerFileName));

        public bool IsElevatedInstance => _isElevated();
        public bool CanElevateViaBroker => _isElevated() || File.Exists(_brokerPath);

        public async Task<PowerBrokerResult> ExecuteBatchAsync(
            IReadOnlyList<PowerBrokerActionItem> actions,
            CancellationToken cancellationToken = default)
        {
            if (actions == null || actions.Count == 0)
                throw new ArgumentException("At least one broker action is required.", nameof(actions));
            if (!File.Exists(_brokerPath))
                throw new InvalidOperationException("Veloce.PowerBroker.exe is unavailable, so elevated changes were not applied.");

            string dataDirectory = _dataDirectoryResolver();
            var request = new PowerBrokerRequest
            {
                Version = PowerBrokerProtocol.BatchVersion,
                RequestId = Guid.NewGuid().ToString("N"),
                Operation = PowerBrokerProtocol.ExecuteBatchOperation,
                RequesterSid = _requesterSid(),
                CreatedUtc = DateTime.UtcNow,
                Actions = new List<PowerBrokerActionItem>(actions)
            };

            string requestPath = PowerBrokerProtocol.GetRequestPath(dataDirectory, request.RequestId);
            string resultPath = PowerBrokerProtocol.GetResultPath(dataDirectory, request.RequestId);
            PowerBrokerProtocol.WriteFileAtomic(requestPath, PowerBrokerProtocol.Serialize(request));
            try
            {
                int exit = _runBrokerOverride != null
                    ? await Task.Run(() => _runBrokerOverride(_brokerPath, requestPath), cancellationToken).ConfigureAwait(false)
                    : await RunBrokerProcessAsync(_brokerPath, requestPath, cancellationToken).ConfigureAwait(false);

                if (!File.Exists(resultPath) || PowerBrokerProtocol.HasReparsePointInPath(resultPath))
                    throw new InvalidOperationException($"The elevated broker exited ({exit}) without writing a result.");

                var result = PowerBrokerProtocol.Deserialize<PowerBrokerResult>(
                    await File.ReadAllTextAsync(resultPath, cancellationToken).ConfigureAwait(false));
                if (result == null || !string.Equals(result.RequestId, request.RequestId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The elevated broker wrote an unreadable result.");

                return result;
            }
            finally
            {
                TryDelete(requestPath);
                TryDelete(resultPath);
            }
        }

        private static bool DefaultIsElevated()
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        private static string DefaultRequesterSid()
        {
            if (!OperatingSystem.IsWindows())
                return "S-1-5-21-0-0-0-1000";
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value
                ?? throw new InvalidOperationException("The current user SID is unavailable.");
        }

        private static async Task<int> RunBrokerProcessAsync(string brokerPath, string requestPath, CancellationToken cancellationToken)
        {
            var start = new ProcessStartInfo
            {
                FileName = brokerPath,
                Arguments = $"--request \"{requestPath}\"",
                Verb = "runas",
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(brokerPath)!
            };

            Process? process;
            try
            {
                process = await Task.Run(() => Process.Start(start), cancellationToken).ConfigureAwait(false);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                throw new OperationCanceledException("The administrator UAC approval was cancelled.", ex);
            }

            if (process == null)
                throw new InvalidOperationException("Veloce.PowerBroker.exe did not start.");

            using (process)
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(BrokerTimeout);
                try
                {
                    await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new InvalidOperationException("Veloce.PowerBroker.exe timed out.");
                }
                return process.ExitCode;
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { }
        }
    }
}
