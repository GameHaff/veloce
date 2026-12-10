using System;
using System.Collections.Generic;
using System.Linq;

namespace Veloce.Management
{
    public enum DiagnosticSeverity
    {
        Ok,
        Warning,
        ActionRecommended
    }

    public enum DiagnosticCategory
    {
        Security,
        Storage,
        TempFiles,
        Startup,
        GamingOptimization
    }

    /// <summary>
    /// One finding from a diagnostic check. Display text is never stored here:
    /// <see cref="TitleKey"/>, <see cref="CauseKey"/> and <see cref="ImpactKey"/>
    /// are <see cref="Veloce.Core.Localization.LocalizationManager"/> keys and
    /// dynamic numbers travel in <see cref="FormatArgs"/> so both languages
    /// render from the same format string.
    /// </summary>
    public sealed class DiagnosticIssue
    {
        public string Id { get; init; } = "";
        public DiagnosticCategory Category { get; init; }
        public DiagnosticSeverity Severity { get; init; }
        public string TitleKey { get; init; } = "";
        public string CauseKey { get; init; } = "";
        public string ImpactKey { get; init; } = "";
        public object?[] FormatArgs { get; init; } = Array.Empty<object?>();
        public string? FixActionId { get; init; }
        public bool CanAutoFix { get; init; }
        public bool IsSafeForBatchFix { get; init; }
        public string? TargetView { get; init; }
        /// <summary>Fix targets: cleaner category names for temp-file cleanup,
        /// security module names for uninstaller launch, optimizer ids for a
        /// preset boost. Empty when the fix is navigation only.</summary>
        public IReadOnlyList<string> FixTargetIds { get; init; } = Array.Empty<string>();

        public string Title => Format(TitleKey);
        public string Cause => Format(CauseKey);
        public string Impact => Format(ImpactKey);

        private string Format(string key)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;
            var loc = Veloce.Core.Localization.LocalizationManager.Instance;
            string template = loc[key];
            if (FormatArgs.Length == 0) return template;
            try { return string.Format(template, FormatArgs); }
            catch (FormatException) { return template; }
        }
    }

    /// <summary>One check that failed in isolation; the rest of the report is unaffected.</summary>
    public sealed class DiagnosticCheckError
    {
        public string CheckId { get; init; } = "";
        public string Message { get; init; } = "";
    }

    public sealed class DiagnosticReport
    {
        public DateTimeOffset CheckedAt { get; init; }
        public IReadOnlyList<DiagnosticIssue> Issues { get; init; } = Array.Empty<DiagnosticIssue>();
        public IReadOnlyList<DiagnosticCheckError> CheckErrors { get; init; } = Array.Empty<DiagnosticCheckError>();
        public bool IsCancelled { get; init; }
        public bool HasScanned { get; init; }

        public int ActionRecommendedCount => Issues.Count(i => i.Severity == DiagnosticSeverity.ActionRecommended);
        public int WarningCount => Issues.Count(i => i.Severity == DiagnosticSeverity.Warning);
        public int OkCount => Issues.Count(i => i.Severity == DiagnosticSeverity.Ok);

        public string SummaryStateKey => !HasScanned
            ? "Diag_Summary_NotScanned"
            : ActionRecommendedCount + WarningCount == 0
                ? "Diag_Summary_Ok"
                : "Diag_Summary_Issues";

        public string SummaryState
        {
            get
            {
                var loc = Veloce.Core.Localization.LocalizationManager.Instance;
                return !HasScanned
                    ? loc["Diag_Summary_NotScanned"]
                    : ActionRecommendedCount + WarningCount == 0
                        ? loc["Diag_Summary_Ok"]
                        : string.Format(loc["Diag_Summary_Issues"], ActionRecommendedCount + WarningCount);
            }
        }
    }

    public sealed class DiagnosticProgressEventArgs : EventArgs
    {
        public string CheckId { get; init; } = "";
        public int CompletedChecks { get; init; }
        public int TotalChecks { get; init; }
    }
}
