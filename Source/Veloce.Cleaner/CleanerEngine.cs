using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Veloce.Cleaner.Modules;
using Veloce.Core.Logging;
using Veloce.Core.Localization;

namespace Veloce.Cleaner
{
    public class CleanerEngine
    {
        private readonly List<ICleanerModule> _modules = new();
        public IReadOnlyList<ICleanerModule> Modules => _modules;

        public CleanerEngine()
            : this(null)
        {
        }

        // Test seam: production uses the fixed module list below; tests can
        // substitute fake modules to verify aggregation without touching disk.
        internal CleanerEngine(IEnumerable<ICleanerModule>? modules)
        {
            if (modules != null)
            {
                _modules.AddRange(modules);
                return;
            }

            _modules.Add(new TempCleaner());
            _modules.Add(new WindowsTempCleaner());
            _modules.Add(new ShaderCacheCleaner());
            _modules.Add(new WindowsErrorReportsCleaner());
            _modules.Add(new ThumbnailCacheCleaner());
            _modules.Add(new BrowserCacheCleaner());
            _modules.Add(new GameLauncherCacheCleaner());
            _modules.Add(new RecycleBinCleaner());
        }

        public async Task<List<CleanerCategoryResult>> ScanAllAsync()
        {
            Logger.Info("Scanning cleanable temporary storage...", "Cleaner");
            var list = new List<CleanerCategoryResult>();
            foreach (var module in _modules)
            {
                try
                {
                    var result = await module.ScanAsync();
                    PopulateMetadata(result);
                    list.Add(result);
                }
                catch (Exception ex)
                {
                    Logger.Error($"Error scanning {module.Name}: {ex.Message}", "Cleaner");
                }
            }
            return list;
        }

        public async Task<CleanerCleanSummary> CleanAllAsync()
        {
            return await CleanSelectedAsync(_modules.Where(module => module is not RecycleBinCleaner).Select(module => module.Name));
        }

        public async Task<CleanerCleanSummary> CleanSelectedAsync(IEnumerable<string> selectedCategoryNames)
        {
            var selectedSet = new HashSet<string>(selectedCategoryNames, StringComparer.OrdinalIgnoreCase);
            Logger.Info($"Executing selective cleanup for {selectedSet.Count} modules...", "Cleaner");
            var summary = new CleanerCleanSummary();

            foreach (var module in _modules)
            {
                if (!selectedSet.Contains(module.Name))
                {
                    continue;
                }

                try
                {
                    var res = await module.CleanAsync();
                    summary.Add(res);
                }
                catch (Exception ex)
                {
                    summary.FailedFiles++;
                    summary.AddSkipped(CleanerCleanSummary.ReasonOther);
                    Logger.Error($"Error cleaning {module.Name}: {ex.Message}", "Cleaner");
                }
            }

            // Q9 wording: the skipped count is the no-attempt skips plus the
            // lock / access-denied delete failures, shown under one term.
            Logger.Info($"Clean complete: Freed {summary.SizeDisplay} ({summary.DeletedFiles} files deleted, {summary.SkippedFileCount} skipped)", "Cleaner");
            return summary;
        }

        private static void PopulateMetadata(CleanerCategoryResult item)
        {
            var loc = LocalizationManager.Instance;

            switch (item.CategoryName.ToLowerInvariant())
            {
                case "user temp files":
                case "user temporary files":
                case "user temp":
                case "temp":
                    item.DisplayName = loc["Cleaner_Item_UserTemp"];
                    item.RoleDescription = loc["Cleaner_Item_UserTemp_Role"];
                    item.ImpactDescription = loc["Cleaner_Item_UserTemp_Impact"];
                    item.Recommendation = loc["Cleaner_Item_UserTemp_Recommendation"];
                    item.RiskLevel = loc["Cleaner_Item_UserTemp_Risk"];
                    break;

                case "windows system temp":
                case "windows temporary files":
                case "windows temp":
                    item.DisplayName = loc["Cleaner_Item_WinTemp"];
                    item.RoleDescription = loc["Cleaner_Item_WinTemp_Role"];
                    item.ImpactDescription = loc["Cleaner_Item_WinTemp_Impact"];
                    item.Recommendation = loc["Cleaner_Item_WinTemp_Recommendation"];
                    item.RiskLevel = loc["Cleaner_Item_WinTemp_Risk"];
                    break;

                case "gpu & directx shader cache":
                case "shader cache":
                case "directx shader cache":
                    item.DisplayName = loc["Cleaner_Item_Shader"];
                    item.RoleDescription = loc["Cleaner_Item_Shader_Role"];
                    item.ImpactDescription = loc["Cleaner_Item_Shader_Impact"];
                    item.Recommendation = loc["Cleaner_Item_Shader_Recommendation"];
                    item.RiskLevel = loc["Cleaner_Item_Shader_Risk"];
                    break;

                case "recycle bin":
                    item.DisplayName = loc["Cleaner_Item_Recycle"];
                    item.RoleDescription = loc["Cleaner_Item_Recycle_Role"];
                    item.ImpactDescription = loc["Cleaner_Item_Recycle_Impact"];
                    item.Recommendation = loc["Cleaner_Item_Recycle_Recommendation"];
                    item.RiskLevel = loc["Cleaner_Item_Recycle_Risk"];
                    break;

                case "windows error reports":
                    item.DisplayName = loc["Cleaner_Item_Wer"];
                    item.RoleDescription = loc["Cleaner_Item_Wer_Role"];
                    item.ImpactDescription = loc["Cleaner_Item_Wer_Impact"];
                    item.Recommendation = loc["Cleaner_Item_Wer_Recommendation"];
                    item.RiskLevel = loc["Cleaner_Item_Wer_Risk"];
                    break;

                case "thumbnail cache":
                    item.DisplayName = loc["Cleaner_Item_Thumbnail"];
                    item.RoleDescription = loc["Cleaner_Item_Thumbnail_Role"];
                    item.ImpactDescription = loc["Cleaner_Item_Thumbnail_Impact"];
                    item.Recommendation = loc["Cleaner_Item_Thumbnail_Recommendation"];
                    item.RiskLevel = loc["Cleaner_Item_Thumbnail_Risk"];
                    break;

                case "browser cache":
                    item.DisplayName = loc["Cleaner_Item_Browser"];
                    item.RoleDescription = loc["Cleaner_Item_Browser_Role"];
                    item.ImpactDescription = loc["Cleaner_Item_Browser_Impact"];
                    item.Recommendation = loc["Cleaner_Item_Browser_Recommendation"];
                    item.RiskLevel = loc["Cleaner_Item_Browser_Risk"];
                    break;

                case "game launcher cache":
                    item.DisplayName = loc["Cleaner_Item_GameLauncher"];
                    item.RoleDescription = loc["Cleaner_Item_GameLauncher_Role"];
                    item.ImpactDescription = loc["Cleaner_Item_GameLauncher_Impact"];
                    item.Recommendation = loc["Cleaner_Item_GameLauncher_Recommendation"];
                    item.RiskLevel = loc["Cleaner_Item_GameLauncher_Risk"];
                    break;

                default:
                    item.DisplayName = item.CategoryName;
                    break;
            }
        }
    }
}
