using System;
using System.IO;
using System.Threading.Tasks;

namespace Veloce.Cleaner.Modules
{
    public class DeliveryOptimizationCacheCleaner : ICleanerModule
    {
        private readonly string? _rootDirectory;

        public DeliveryOptimizationCacheCleaner() : this(null) { }

        internal DeliveryOptimizationCacheCleaner(string? rootDirectory)
        {
            _rootDirectory = rootDirectory;
        }

        public string Name => "Delivery Optimization Cache";
        public string Description => "Cleans downloaded Windows Update peer/delivery cache files while preserving update service.";

        private string ResolveRoot()
        {
            if (!string.IsNullOrWhiteSpace(_rootDirectory))
                return _rootDirectory;

            string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (string.IsNullOrWhiteSpace(windir))
                windir = Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows";

            return Path.Combine(
                windir,
                "ServiceProfiles",
                "NetworkService",
                "AppData",
                "Local",
                "Microsoft",
                "Windows",
                "DeliveryOptimization",
                "Cache");
        }

        public Task<CleanerCategoryResult> ScanAsync()
        {
            return Task.Run(() =>
            {
                var (bytes, count) = SafeDirectoryCleaner.ScanDirectory(ResolveRoot());
                return new CleanerCategoryResult
                {
                    CategoryName = Name,
                    Description = Description,
                    BytesTotal = bytes,
                    FileCount = count,
                    RequiresExplicitSelection = true,
                    IsSelected = false
                };
            });
        }

        public Task<CleanerCleanSummary> CleanAsync() =>
            Task.Run(() => SafeDirectoryCleaner.CleanDirectory(ResolveRoot()));
    }
}
