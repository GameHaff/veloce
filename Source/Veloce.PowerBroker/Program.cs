using System;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Veloce.Core.PowerBroker;
using Veloce.Native;
using Veloce.Optimization.Optimizers;

namespace Veloce.PowerBroker
{
    /// <summary>
    /// The elevated half of the power plan flow. It performs exactly one validated
    /// operation: activate the power scheme named by a request that the validator
    /// corroborated against the requester's own recovery record. It never writes to
    /// the recovery store itself, and it resolves every path from the requester's
    /// SID, so approving the prompt with a different administrator account still
    /// reads and reports in the requesting user's profile.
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

            var schemes = PowerPlanOptimizer.EnumerateAllSchemes().Select(scheme => scheme.Guid).ToList();
            Guid active = PowerPlanOptimizer.GetActiveSchemeGuid();
            var validation = PowerBrokerRequestValidator.Validate(
                request,
                requestPath!,
                ProfilePathForSid,
                snapshotId => ReadSnapshot(request, snapshotId),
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
                        validation.Error ?? "The request was refused.");
                return ExitRefused;
            }

            // Consume single-use request before mutating system power state.
            TryDelete(requestPath!);

            var target = request.TargetSchemeGuid;
            uint setResult = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref target);
            Guid observed = PowerPlanOptimizer.GetActiveSchemeGuid();
            bool applied = setResult == 0 && observed == target;
            if (!TryWriteResult(validation.DataDirectory, request,
                    applied ? PowerBrokerOutcome.Applied : PowerBrokerOutcome.Failed,
                    observed,
                    applied ? "Applied." : $"PowerSetActiveScheme returned {setResult}; the active scheme is {observed}."))
                return ExitRefused;
            return applied ? ExitApplied : ExitFailed;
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
            // The snapshot path is derived from the requester's profile, never from
            // this process's own data directory: the broker may run under a different
            // administrator account than the user who asked for the change.
            string? profile = ProfilePathForSid(request.RequesterSid);
            if (profile == null) return null;
            string path = Path.Combine(profile, "AppData", "Local", "Veloce", "Snapshots", snapshotId + ".json");
            if (!IsReadableBrokerFile(path, PowerBrokerProtocol.MaxSnapshotFileBytes, requireRequestFileName: false))
                return null;
            return File.ReadAllText(path);
        }

        private static string? ProfilePathForSid(string sid)
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
            if (key?.GetValue("ProfileImagePath") is string raw)
                return Environment.ExpandEnvironmentVariables(raw);
            return null;
        }

        private static bool TryWriteResult(string dataDirectory, PowerBrokerRequest request,
            PowerBrokerOutcome outcome, Guid observed, string message)
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var result = new PowerBrokerResult
                {
                    RequestId = request.RequestId,
                    Outcome = outcome,
                    ObservedActiveSchemeGuid = observed,
                    BrokerSid = identity.User?.Value ?? string.Empty,
                    Message = message,
                    CompletedUtc = DateTime.UtcNow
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
