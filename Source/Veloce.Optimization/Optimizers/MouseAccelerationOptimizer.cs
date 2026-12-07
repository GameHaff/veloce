using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Native;

namespace Veloce.Optimization.Optimizers
{
    internal interface IMouseParametersProvider
    {
        int[] GetMouseParameters();
        bool SetMouseParameters(int[] values);
    }

    internal sealed class Win32MouseParametersProvider : IMouseParametersProvider
    {
        public int[] GetMouseParameters()
        {
            var mouseParams = new int[3];
            if (!NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETMOUSE, 0, mouseParams, 0))
                throw new InvalidOperationException("SystemParametersInfo(SPI_GETMOUSE) failed.");
            return mouseParams;
        }

        public bool SetMouseParameters(int[] values)
        {
            var copy = new int[3];
            Array.Copy(values, copy, 3);
            return NativeMethods.SystemParametersInfo(
                NativeMethods.SPI_SETMOUSE,
                0,
                copy,
                NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);
        }
    }

    public class MouseAccelerationOptimizer : IOptimizer
    {
        private readonly IMouseParametersProvider _provider;
        private readonly bool _customProvider;

        public MouseAccelerationOptimizer()
            : this(new Win32MouseParametersProvider(), isCustomProvider: false)
        {
        }

        internal MouseAccelerationOptimizer(IMouseParametersProvider provider, bool isCustomProvider = true)
        {
            _provider = provider;
            _customProvider = isCustomProvider;
        }

        public string Id => "MouseAcceleration";
        public string Name => LocalizationManager.Instance["Opt_MouseAcceleration"];
        public string Description => LocalizationManager.Instance["Opt_MouseAcceleration_Desc"];
        public OptimizationRiskLevel RiskLevel => OptimizationRiskLevel.Safe;
        public OptimizationScope Scope => OptimizationScope.Session;
        public string CategoryKey => "Gaming";
        public bool RequiresElevation => false;
        public bool RequiresReboot => false;
        public string TechnicalTarget => "User32!SystemParametersInfo(SPI_GETMOUSE / SPI_SETMOUSE) [t1, t2, accel]";
        public string TargetValueDisplay => "0,0,0 (Enhance Pointer Precision OFF)";

        public bool IsSupported() => OperatingSystem.IsWindows() || _customProvider;

        public Task<string> QueryCurrentValueAsync()
        {
            if (!IsSupported()) return Task.FromResult("Unsupported");
            try
            {
                int[] values = _provider.GetMouseParameters();
                string serialized = Serialize(values);
                bool disabled = values[0] == 0 && values[1] == 0 && values[2] == 0;
                return Task.FromResult(disabled ? $"Raw Input / No Accel ({serialized})" : $"Accel Active ({serialized})");
            }
            catch
            {
                return Task.FromResult("Unknown");
            }
        }

        public Task<OptimizerLiveState> QueryLiveStateAsync()
        {
            if (!IsSupported())
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unsupported, "Unsupported"));
            try
            {
                int[] values = _provider.GetMouseParameters();
                string serialized = Serialize(values);
                bool disabled = values[0] == 0 && values[1] == 0 && values[2] == 0;
                return Task.FromResult(new OptimizerLiveState(
                    disabled ? OptimizerLiveStatus.Optimized : OptimizerLiveStatus.Default,
                    disabled ? $"Disabled ({serialized})" : $"Windows Default ({serialized})",
                    serialized));
            }
            catch
            {
                return Task.FromResult(new OptimizerLiveState(OptimizerLiveStatus.Unknown, "Unknown"));
            }
        }

        public Task<OptimizationResult> ApplyAsync(SnapshotRecord snapshot, PerformanceProfileType profile, Process? gameProcess = null)
        {
            if (!IsSupported())
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Unsupported,
                    Message = "Mouse acceleration adjustment requires Windows."
                });
            }

            try
            {
                int[] beforeArr = _provider.GetMouseParameters();
                string before = Serialize(beforeArr);
                const string target = "0,0,0";

                if (before == target)
                {
                    return Task.FromResult(new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Skipped,
                        Message = "Mouse acceleration (Enhance pointer precision) is already disabled."
                    });
                }

                var item = snapshot.RecordPendingChange(new SnapshotItem
                {
                    Category = Id,
                    TargetName = "MouseParameters",
                    BeforeValue = before,
                    TargetValue = target
                });

                bool ok;
                try
                {
                    ok = _provider.SetMouseParameters(new[] { 0, 0, 0 });
                }
                catch
                {
                    try { item.RecordObservedValue(Serialize(_provider.GetMouseParameters()), false); } catch { }
                    throw;
                }

                string actual = Serialize(_provider.GetMouseParameters());
                bool verified = ok && actual == target;
                item.RecordObservedValue(actual, verified);

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = verified ? OptimizerStatus.Success : OptimizerStatus.Failed,
                    BeforeValue = before,
                    TargetValue = target,
                    ActualValue = actual,
                    Message = verified
                        ? "Disabled mouse acceleration for the game session."
                        : "Could not verify mouse acceleration parameters."
                });
            }
            catch (Exception ex)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = ex.Message
                });
            }
        }

        public Task<OptimizationResult> RestoreAsync(SnapshotRecord snapshot)
        {
            var item = snapshot.Items.FirstOrDefault(i => i.Category == Id && i.NeedsRestore);
            if (item == null)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "No mouse acceleration change requires restoration."
                });
            }

            return RestoreItemAsync(snapshot, item);
        }

        public Task<OptimizationResult> RestoreItemAsync(SnapshotRecord snapshot, SnapshotItem item)
        {
            if (!item.NeedsRestore)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Skipped,
                    Message = "No mouse acceleration change requires restoration."
                });
            }

            if (!TryParse(item.BeforeValue, out int[] beforeArr))
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = "Stored mouse parameters in snapshot are invalid."
                });
            }

            try
            {
                string current = Serialize(_provider.GetMouseParameters());
                if (string.Equals(current, item.BeforeValue, StringComparison.Ordinal))
                {
                    return Task.FromResult(new OptimizationResult
                    {
                        OptimizerName = Name,
                        RiskLevel = RiskLevel,
                        Status = OptimizerStatus.Skipped,
                        RestoreAlreadySatisfied = true,
                        Message = "Original mouse acceleration parameters are already active."
                    });
                }

                if (RestoreValueGuard.Check(this, item, current) is { } guarded)
                    return Task.FromResult(guarded);

                bool set = _provider.SetMouseParameters(beforeArr);
                string observed = Serialize(_provider.GetMouseParameters());
                bool verified = set && string.Equals(observed, item.BeforeValue, StringComparison.Ordinal);

                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = verified ? OptimizerStatus.Success : OptimizerStatus.Failed,
                    Message = verified
                        ? $"Restored mouse parameters to [{item.BeforeValue}]."
                        : "Could not verify mouse parameter restoration."
                });
            }
            catch (Exception ex)
            {
                return Task.FromResult(new OptimizationResult
                {
                    OptimizerName = Name,
                    RiskLevel = RiskLevel,
                    Status = OptimizerStatus.Failed,
                    Message = ex.Message
                });
            }
        }

        internal static string Serialize(int[] values)
        {
            if (values == null || values.Length < 3)
                throw new ArgumentException("Mouse parameters must have 3 elements.", nameof(values));
            return string.Create(CultureInfo.InvariantCulture, $"{values[0]},{values[1]},{values[2]}");
        }

        internal static bool TryParse(string? raw, out int[] values)
        {
            values = new int[3];
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string[] parts = raw.Split(',');
            if (parts.Length != 3) return false;
            for (int i = 0; i < 3; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) || num < 0)
                    return false;
                values[i] = num;
            }
            return true;
        }
    }
}
