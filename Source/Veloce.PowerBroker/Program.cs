using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Veloce.Core.PowerBroker;
using Veloce.Native;

namespace Veloce.PowerBroker;

/// <summary>
/// Elevated half of Veloce: executes legacy active power-scheme switches or whitelisted action batches
/// corroborated against the requester's snapshot and backup records under ProfileList\&lt;RequesterSid&gt;.
/// </summary>
internal static class Program
{
    private const int ExitApplied = 0, ExitRefused = 2, ExitFailed = 3, ExitBadRequest = 4;
    private static readonly Regex RequestFileNamePattern = new(@"^[0-9a-fA-F]{32}\.request\.json$", RegexOptions.Compiled);

    private static int Main(string[] args)
    {
        string? requestPath = null;
        for (int i = 0; i + 1 < args.Length; i++)
            if (args[i] == "--request") requestPath = args[i + 1];
        if (!IsReadableBrokerFile(requestPath, PowerBrokerProtocol.MaxRequestFileBytes, requireRequestFileName: true)) return ExitBadRequest;

        PowerBrokerRequest? request;
        try { request = PowerBrokerProtocol.Deserialize<PowerBrokerRequest>(File.ReadAllText(requestPath!)); }
        catch { return ExitBadRequest; }
        if (request == null) return ExitBadRequest;

        var schemes = ElevatedActionExecutor.EnumeratePowerSchemeGuids();
        Guid active = ElevatedActionExecutor.GetActivePowerSchemeGuid();
        PowerBrokerValidation validation;
        try
        {
            validation = PowerBrokerRequestValidator.ValidateBatch(
                request, requestPath!, ProfilePathForSid,
                snapshotId => ReadRelativeDataFile(request, Path.Combine("Snapshots", snapshotId + ".json")),
                relativePath => ReadRelativeDataFile(request, relativePath),
                schemes, active, DateTime.UtcNow);
        }
        catch { return ExitBadRequest; }

        if (validation.DataDirectory != null)
        {
            string resultPath = PowerBrokerProtocol.GetResultPath(validation.DataDirectory, request.RequestId);
            if (File.Exists(resultPath) || PowerBrokerProtocol.HasReparsePointInPath(validation.DataDirectory))
            { TryDelete(requestPath!); return ExitRefused; }
        }

        if (!validation.IsValid || validation.DataDirectory == null)
        {
            if (validation.DataDirectory != null)
                TryWriteResult(validation.DataDirectory, request, PowerBrokerOutcome.Refused, active, validation.Error ?? "The request was refused.", []);
            return ExitRefused;
        }

        // Consume single-use request before mutating any system state.
        if (!ConsumeRequestFile(requestPath!))
        {
            TryWriteResult(validation.DataDirectory, request, PowerBrokerOutcome.Refused, active, "Could not consume the single-use request file.", []);
            return ExitRefused;
        }

        if (request.Version == PowerBrokerProtocol.CurrentVersion)
        {
            var target = request.TargetSchemeGuid;
            uint setResult = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref target);
            Guid observed = ElevatedActionExecutor.GetActivePowerSchemeGuid();
            bool applied = setResult == 0 && observed == target;
            return TryWriteResult(validation.DataDirectory, request, applied ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed, observed,
                applied ? "Applied." : $"PowerSetActiveScheme returned {setResult}; the active scheme is {observed}.", [])
                ? (applied ? ExitApplied : ExitFailed) : ExitRefused;
        }

        var actionResults = new List<PowerBrokerActionResult>(request.Actions.Count);
        for (int i = 0; i < request.Actions.Count; i++)
            actionResults.Add(ElevatedActionExecutor.ExecuteAction(i, request.Actions[i], rel => ReadRelativeDataFile(request, rel)));

        bool allApplied = actionResults.All(r => r.Outcome == PowerBrokerOutcome.Applied);
        string msg = allApplied ? $"Applied {actionResults.Count} whitelisted action(s)."
            : $"{actionResults.Count(r => r.Outcome == PowerBrokerOutcome.Applied)}/{actionResults.Count} action(s) applied.";
        return TryWriteResult(validation.DataDirectory, request, allApplied ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
            ElevatedActionExecutor.GetActivePowerSchemeGuid(), msg, actionResults) ? (allApplied ? ExitApplied : ExitFailed) : ExitRefused;
    }

    private static bool IsReadableBrokerFile(string? path, int maxBytes, bool requireRequestFileName)
    {
        try
        {
            if (!PowerBrokerProtocol.IsSafeLocalFilePath(path)) return false;
            string fullPath = Path.GetFullPath(path!);
            if (requireRequestFileName && !RequestFileNamePattern.IsMatch(Path.GetFileName(fullPath))) return false;
            if (PowerBrokerProtocol.HasReparsePointInPath(fullPath)) return false;
            var info = new FileInfo(fullPath);
            return info.Exists && info.Length > 0 && info.Length <= maxBytes;
        }
        catch { return false; }
    }

    private static string? ReadRelativeDataFile(PowerBrokerRequest request, string relativePath)
    {
        // Resolve strictly from requester's ProfileList\<SID>, never broker environment or arbitrary inputs.
        string? profile = ProfilePathForSid(request.RequesterSid);
        if (profile == null) return null;
        string dataRoot = Path.GetFullPath(Path.Combine(profile, "AppData", "Local", "Veloce"));
        string fullPath = Path.GetFullPath(Path.Combine(dataRoot, relativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar)));
        string rootWithSep = Path.TrimEndingDirectorySeparator(dataRoot) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase) &&
               IsReadableBrokerFile(fullPath, PowerBrokerProtocol.MaxSnapshotFileBytes, requireRequestFileName: false)
            ? File.ReadAllText(fullPath) : null;
    }

    private static string? ProfilePathForSid(string sid)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
        return key?.GetValue("ProfileImagePath") is string raw ? Environment.ExpandEnvironmentVariables(raw) : null;
    }

    private static bool TryWriteResult(string dataDir, PowerBrokerRequest request, PowerBrokerOutcome outcome, Guid observed, string message, List<PowerBrokerActionResult> actionResults)
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            PowerBrokerProtocol.WriteFileAtomic(PowerBrokerProtocol.GetResultPath(dataDir, request.RequestId), PowerBrokerProtocol.Serialize(new PowerBrokerResult
            {
                Version = request.Version, RequestId = request.RequestId, Outcome = outcome, ObservedActiveSchemeGuid = observed,
                BrokerSid = identity.User?.Value ?? string.Empty, Message = message, CompletedUtc = DateTime.UtcNow, ActionResults = actionResults
            }));
            return true;
        }
        catch { return false; }
    }

    private static bool ConsumeRequestFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return !File.Exists(path);
        }
        catch { return false; }
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}
