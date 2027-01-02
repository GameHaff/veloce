using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.PowerBroker;
using Veloce.Core.Storage;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers;

public sealed class BrokerPowerSchemeSetter : IPowerSchemeSetter
{
    internal const string BrokerFileName = "Veloce.PowerBroker.exe";
    private static readonly TimeSpan BrokerTimeout = TimeSpan.FromMinutes(5);
    private readonly Func<string> _dataDirectoryResolver;
    private readonly string _brokerPath;
    private readonly Func<bool> _isElevated;
    private readonly Func<string> _requesterSid;
    private readonly Func<string, string, int>? _runBrokerOverride;

    public BrokerPowerSchemeSetter() : this(VeloceDataPaths.GetBaseDirectory, Path.Combine(AppContext.BaseDirectory, BrokerFileName), null, null, null) { }

    internal BrokerPowerSchemeSetter(string dataDirectory, string brokerPath, Func<bool>? isElevated, Func<string>? requesterSid, Func<string, string, int>? runBroker)
        : this(() => dataDirectory, brokerPath, isElevated, requesterSid, runBroker) { }

    private BrokerPowerSchemeSetter(Func<string> dataDirectoryResolver, string brokerPath, Func<bool>? isElevated, Func<string>? requesterSid, Func<string, string, int>? runBroker)
    {
        _dataDirectoryResolver = dataDirectoryResolver;
        _brokerPath = brokerPath;
        _isElevated = isElevated ?? DefaultIsElevated;
        _requesterSid = requesterSid ?? DefaultRequesterSid;
        _runBrokerOverride = runBroker;
    }

    public static bool IsBrokerAvailable() => File.Exists(Path.Combine(AppContext.BaseDirectory, BrokerFileName));
    public uint SetActiveScheme(Guid schemeGuid, PowerSchemeSetContext context) => SetActiveSchemeAsync(schemeGuid, context, CancellationToken.None).GetAwaiter().GetResult();

    public async Task<uint> SetActiveSchemeAsync(Guid schemeGuid, PowerSchemeSetContext context, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows() && _runBrokerOverride == null)
            throw new PlatformNotSupportedException("Power scheme switching is only supported on Windows.");
        if (_isElevated()) return NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid);
        if (!File.Exists(_brokerPath)) throw new InvalidOperationException("The Veloce power broker is missing, so the power plan was not changed.");
        string dataDirectory = _dataDirectoryResolver();
        var request = new PowerBrokerRequest
        {
            RequestId = Guid.NewGuid().ToString("N"), Operation = PowerBrokerProtocol.SetActiveSchemeOperation, TargetSchemeGuid = schemeGuid,
            ExpectedActiveSchemeGuid = context.ExpectedActiveSchemeGuid, SnapshotId = context.SnapshotId, RequesterSid = _requesterSid(), CreatedUtc = DateTime.UtcNow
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
                throw new InvalidOperationException($"The power broker exited ({exit}) without reporting a result. The power plan was not changed.");
            var result = PowerBrokerProtocol.Deserialize<PowerBrokerResult>(await File.ReadAllTextAsync(resultPath, cancellationToken).ConfigureAwait(false));
            if (result == null || result.RequestId != request.RequestId) throw new InvalidOperationException("The power broker reported an unreadable result. The power plan was not changed.");
            return result.Outcome == PowerBrokerOutcome.Applied ? 0u : throw new InvalidOperationException(result.Message.Length > 0 ? result.Message : "The power broker did not apply the change.");
        }
        finally { TryDelete(requestPath); TryDelete(resultPath); }
    }

    private static bool DefaultIsElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static string DefaultRequesterSid()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows SID is unavailable on this platform.");
        using var id = WindowsIdentity.GetCurrent();
        return id.User?.Value ?? throw new InvalidOperationException("The current user SID is unavailable.");
    }

    private static async Task<int> RunBrokerProcessAsync(string brokerPath, string requestPath, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo { FileName = brokerPath, Arguments = $"--request \"{requestPath}\"", Verb = "runas", UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(brokerPath)! };
        Process? process;
        try { process = await Task.Run(() => Process.Start(start), cancellationToken).ConfigureAwait(false); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { throw new OperationCanceledException("The administrator approval was cancelled. The power plan was not changed.", ex); }
        if (process == null) throw new InvalidOperationException("The power broker did not start.");
        using (process)
        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeoutCts.CancelAfter(BrokerTimeout);
            try { await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new InvalidOperationException("The power broker did not answer in time. The power plan was not changed."); }
            return process.ExitCode;
        }
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}
