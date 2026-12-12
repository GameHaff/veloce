using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.PowerBroker;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
    /// <summary>
    /// Routes one power scheme change through the elevated Veloce.PowerBroker helper
    /// so the app itself can run unelevated. The recovery record is already persisted
    /// by the caller; this setter writes a single-use request into the user's own data
    /// store and the broker re-validates the target, the expected current value and
    /// the requester SID before it changes anything. When the process is already
    /// elevated the change is applied directly, with no helper involved.
    /// </summary>
    public sealed class BrokerPowerSchemeSetter : IPowerSchemeSetter, ICoreParkingSetter
    {
        internal const string BrokerFileName = "Veloce.PowerBroker.exe";
        private static readonly TimeSpan BrokerTimeout = TimeSpan.FromMinutes(5);

        private readonly string _dataDirectory;
        private readonly string _brokerPath;
        private readonly Func<bool> _isElevated;
        private readonly Func<string> _requesterSid;
        private readonly Func<string, string, int>? _runBrokerOverride;

        public BrokerPowerSchemeSetter()
            : this(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Veloce"),
                Path.Combine(AppContext.BaseDirectory, BrokerFileName),
                null, null, null)
        {
        }

        internal BrokerPowerSchemeSetter(string dataDirectory, string brokerPath,
            Func<bool>? isElevated, Func<string>? requesterSid, Func<string, string, int>? runBroker)
        {
            _dataDirectory = dataDirectory;
            _brokerPath = brokerPath;
            _isElevated = isElevated ?? DefaultIsElevated;
            _requesterSid = requesterSid ?? DefaultRequesterSid;
            _runBrokerOverride = runBroker;
        }

        public static bool IsBrokerAvailable() =>
            File.Exists(Path.Combine(AppContext.BaseDirectory, BrokerFileName));

        public uint SetActiveScheme(Guid schemeGuid, PowerSchemeSetContext context) =>
            SetActiveSchemeAsync(schemeGuid, context, CancellationToken.None).GetAwaiter().GetResult();

        public async Task<uint> SetActiveSchemeAsync(Guid schemeGuid, PowerSchemeSetContext context, CancellationToken cancellationToken = default)
        {
            if (_isElevated())
                return NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid);
            if (!File.Exists(_brokerPath))
                throw new InvalidOperationException("The Veloce power broker is missing, so the power plan was not changed.");

            var request = new PowerBrokerRequest
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Operation = PowerBrokerProtocol.SetActiveSchemeOperation,
                TargetSchemeGuid = schemeGuid,
                ExpectedActiveSchemeGuid = context.ExpectedActiveSchemeGuid,
                SnapshotId = context.SnapshotId,
                RequesterSid = _requesterSid(),
                CreatedUtc = DateTime.UtcNow
            };
            return await ExecuteBrokerRequestAsync(request, cancellationToken).ConfigureAwait(false);
        }

        public uint SetCoreParkingMinCores(Guid schemeGuid, uint targetPercent, uint expectedPercent, string snapshotId)
        {
            if (_isElevated())
            {
                Guid subGroup = NativeMethods.GUID_PROCESSOR_SETTINGS_SUBGROUP;
                Guid setting = NativeMethods.GUID_CORE_PARKING_MIN_CORES;
                uint write = NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref schemeGuid, ref subGroup, ref setting, targetPercent);
                if (write != 0) return write;
                // Reactivate the scheme so the new value takes effect when it
                // is the active one; harmless when it is not.
                return NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid);
            }
            if (!File.Exists(_brokerPath))
                throw new InvalidOperationException("The Veloce power broker is missing, so core parking was not changed.");

            var request = new PowerBrokerRequest
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Operation = PowerBrokerProtocol.SetCoreParkingOperation,
                TargetSchemeGuid = schemeGuid,
                ExpectedActiveSchemeGuid = schemeGuid,
                TargetCoreParkingPercent = checked((int)targetPercent),
                ExpectedCoreParkingPercent = checked((int)expectedPercent),
                SnapshotId = snapshotId,
                RequesterSid = _requesterSid(),
                CreatedUtc = DateTime.UtcNow
            };
            return ExecuteBrokerRequestAsync(request, CancellationToken.None).GetAwaiter().GetResult();
        }

        private async Task<uint> ExecuteBrokerRequestAsync(PowerBrokerRequest request, CancellationToken cancellationToken)
        {
            string requestPath = PowerBrokerProtocol.GetRequestPath(_dataDirectory, request.RequestId);
            string resultPath = PowerBrokerProtocol.GetResultPath(_dataDirectory, request.RequestId);
            PowerBrokerProtocol.WriteFileAtomic(requestPath, PowerBrokerProtocol.Serialize(request));
            try
            {
                int exit = _runBrokerOverride != null
                    ? await Task.Run(() => _runBrokerOverride(_brokerPath, requestPath), cancellationToken).ConfigureAwait(false)
                    : await RunBrokerProcessAsync(_brokerPath, requestPath, cancellationToken).ConfigureAwait(false);
                if (!File.Exists(resultPath) || PowerBrokerProtocol.HasReparsePointInPath(resultPath))
                    throw new InvalidOperationException($"The power broker exited ({exit}) without reporting a result. No change was made.");
                var result = PowerBrokerProtocol.Deserialize<PowerBrokerResult>(
                    await File.ReadAllTextAsync(resultPath, cancellationToken).ConfigureAwait(false));
                if (result == null || result.RequestId != request.RequestId)
                    throw new InvalidOperationException("The power broker reported an unreadable result. No change was made.");
                return result.Outcome switch
                {
                    PowerBrokerOutcome.Applied => 0u,
                    _ => throw new InvalidOperationException(
                        result.Message.Length > 0 ? result.Message : "The power broker did not apply the change.")
                };
            }
            finally
            {
                TryDelete(requestPath);
                TryDelete(resultPath);
            }
        }

        private static bool DefaultIsElevated()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        private static string DefaultRequesterSid()
        {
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
                throw new InvalidOperationException("The administrator approval was cancelled. The power plan was not changed.", ex);
            }
            if (process == null)
                throw new InvalidOperationException("The power broker did not start.");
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
                    throw new InvalidOperationException("The power broker did not answer in time. The power plan was not changed.");
                }
                return process.ExitCode;
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { /* best effort cleanup of single-use files */ }
        }
    }
}
