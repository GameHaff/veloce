using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Veloce.Core.PowerBroker;
using Veloce.Native;

namespace Veloce.PowerBroker
{
    /// <summary>
    /// The elevated half of Veloce. Executes either legacy v1 active power-scheme switches
    /// or v2 whitelisted action batches corroborated against the requester's own snapshot
    /// and backup records resolved from ProfileList\&lt;RequesterSid&gt;.
    /// </summary>
    internal static class Program
    {
        private const int ExitApplied = 0;
        private const int ExitRefused = 2;
        private const int ExitFailed = 3;
        private const int ExitBadRequest = 4;
        private static readonly Regex RequestFileNamePattern = new(@"^[0-9a-fA-F]{32}\.request\.json$", RegexOptions.Compiled);

        private static int Main(string[] args)
        {
            string? requestPath = null;
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "--request") requestPath = args[i + 1];
            if (!IsReadableBrokerFile(requestPath, PowerBrokerProtocol.MaxRequestFileBytes, requireRequestFileName: true))
                return ExitBadRequest;

            PowerBrokerRequest? request;
            try { request = PowerBrokerProtocol.Deserialize<PowerBrokerRequest>(File.ReadAllText(requestPath!)); }
            catch { return ExitBadRequest; }
            if (request == null) return ExitBadRequest;

            var schemes = ElevatedActionExecutor.EnumeratePowerSchemeGuids();
            Guid active = ElevatedActionExecutor.GetActivePowerSchemeGuid();
            var validation = PowerBrokerRequestValidator.ValidateBatch(
                request,
                requestPath!,
                ProfilePathForSid,
                snapshotId => ReadSnapshot(request, snapshotId),
                relativePath => ReadRelativeDataFile(request, relativePath),
                schemes,
                active,
                DateTime.UtcNow);

            if (validation.DataDirectory != null)
            {
                string resultPath = PowerBrokerProtocol.GetResultPath(validation.DataDirectory, request.RequestId);
                if (File.Exists(resultPath) || PowerBrokerProtocol.HasReparsePointInPath(validation.DataDirectory))
                {
                    TryDelete(requestPath!);
                    return ExitRefused;
                }
            }

            if (!validation.IsValid || validation.DataDirectory == null)
            {
                if (validation.DataDirectory != null)
                    TryWriteResult(validation.DataDirectory, request, PowerBrokerOutcome.Refused, active,
                        validation.Error ?? "The request was refused.", new List<PowerBrokerActionResult>());
                return ExitRefused;
            }

            // Consume single-use request before mutating any system state.
            TryDelete(requestPath!);

            if (request.Version == PowerBrokerProtocol.CurrentVersion)
            {
                var target = request.TargetSchemeGuid;
                uint setResult = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref target);
                Guid observed = ElevatedActionExecutor.GetActivePowerSchemeGuid();
                bool applied = setResult == 0 && observed == target;
                if (!TryWriteResult(validation.DataDirectory, request,
                        applied ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                        observed,
                        applied ? "Applied." : $"PowerSetActiveScheme returned {setResult}; the active scheme is {observed}.",
                        new List<PowerBrokerActionResult>()))
                    return ExitRefused;
                return applied ? ExitApplied : ExitFailed;
            }

            var actionResults = new List<PowerBrokerActionResult>(request.Actions.Count);
            for (int i = 0; i < request.Actions.Count; i++)
            {
                var result = ElevatedActionExecutor.ExecuteAction(
                    i,
                    request.Actions[i],
                    relativePath => ReadRelativeDataFile(request, relativePath));
                actionResults.Add(result);
            }

            bool allApplied = actionResults.All(r => r.Outcome == PowerBrokerOutcome.Applied);
            Guid observedScheme = ElevatedActionExecutor.GetActivePowerSchemeGuid();
            string summaryMessage = allApplied
                ? $"Applied {actionResults.Count} whitelisted action(s)."
                : $"{actionResults.Count(r => r.Outcome == PowerBrokerOutcome.Applied)}/{actionResults.Count} action(s) applied.";

            if (!TryWriteResult(
                    validation.DataDirectory,
                    request,
                    allApplied ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                    observedScheme,
                    summaryMessage,
                    actionResults))
                return ExitRefused;

            return allApplied ? ExitApplied : ExitFailed;
        }

        private static bool IsReadableBrokerFile(string? path, int maxBytes, bool requireRequestFileName)
        {
            try
            {
                if (!PowerBrokerProtocol.IsSafeLocalFilePath(path)) return false;
                string fullPath = Path.GetFullPath(path!);
                if (requireRequestFileName && !RequestFileNamePattern.IsMatch(Path.GetFileName(fullPath)))
                    return false;
                if (PowerBrokerProtocol.HasReparsePointInPath(fullPath)) return false;
                var info = new FileInfo(fullPath);
                return info.Exists && info.Length > 0 && info.Length <= maxBytes;
            }
            catch
            {
                return false;
            }
        }

        private static string? ReadSnapshot(PowerBrokerRequest request, string snapshotId)
        {
            return ReadRelativeDataFile(request, Path.Combine("Snapshots", snapshotId + ".json"));
        }

        private static string? ReadRelativeDataFile(PowerBrokerRequest request, string relativePath)
        {
            // Every path is resolved from the requester's ProfileList\<SID>, never from
            // the broker's own environment or arbitrary inputs.
            string? profile = ProfilePathForSid(request.RequesterSid);
            if (profile == null) return null;
            string dataRoot = Path.GetFullPath(Path.Combine(profile, "AppData", "Local", "Veloce"));
            string normalizedRel = relativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            string fullPath = Path.GetFullPath(Path.Combine(dataRoot, normalizedRel));
            string rootWithSep = Path.TrimEndingDirectorySeparator(dataRoot) + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                return null;
            if (!IsReadableBrokerFile(fullPath, PowerBrokerProtocol.MaxSnapshotFileBytes, requireRequestFileName: false))
                return null;
            return File.ReadAllText(fullPath);
        }

        private static string? ProfilePathForSid(string sid)
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
            if (key?.GetValue("ProfileImagePath") is string raw)
                return Environment.ExpandEnvironmentVariables(raw);
            return null;
        }

        private static bool TryWriteResult(
            string dataDirectory,
            PowerBrokerRequest request,
            PowerBrokerOutcome outcome,
            Guid observed,
            string message,
            List<PowerBrokerActionResult> actionResults)
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var result = new PowerBrokerResult
                {
                    Version = request.Version,
                    RequestId = request.RequestId,
                    Outcome = outcome,
                    ObservedActiveSchemeGuid = observed,
                    BrokerSid = identity.User?.Value ?? string.Empty,
                    Message = message,
                    CompletedUtc = DateTime.UtcNow,
                    ActionResults = actionResults
                };
                PowerBrokerProtocol.WriteFileAtomic(
                    PowerBrokerProtocol.GetResultPath(dataDirectory, request.RequestId),
                    PowerBrokerProtocol.Serialize(result));
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { }
        }
    }
}
