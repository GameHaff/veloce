using System;
using System.Linq;
using Veloce.Core.Localization;

namespace Veloce.Core.Metadata
{
    public class ItemExplanation
    {
        public string Identifier { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Publisher { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string RoleDescription { get; set; } = string.Empty;
        public string ImpactDescription { get; set; } = string.Empty;
        public string RecommendationText { get; set; } = string.Empty;
        public string RiskText { get; set; } = string.Empty;
        public string RiskLevel { get; set; } = "Low"; // Safe, Low, Medium, High, Protected, Unknown
        public string RecommendationCode { get; set; } = "Keep"; // Keep, Optional, RemoveConsidered, DisableConsidered, Protected, NeedsReview
        public bool IsProtected { get; set; }
        public bool CanDisableOrRemove => !IsProtected && RecommendationCode != "Protected" && RecommendationCode != "NeedsReview";
        public string SourceInfo { get; set; } = string.Empty;

        // Extended technical specification and preview metadata for Detail Drawer
        public string TechnicalTarget { get; set; } = string.Empty;
        public string CurrentValueDisplay { get; set; } = string.Empty;
        public string TargetValueDisplay { get; set; } = string.Empty;
        public bool RequiresElevation { get; set; }
        public bool RequiresReboot { get; set; }
        public bool ShowTechnicalPreview => !string.IsNullOrWhiteSpace(TechnicalTarget) || !string.IsNullOrWhiteSpace(CurrentValueDisplay);
        public object? SourceModel { get; set; }
        public bool CanUnclassifiedAppRemove { get; set; }
        public bool UnclassifiedRemoveConsent { get; set; }
    }

    public static class ExplanationMetadataRepository
    {
        private static bool IsCurrentKorean(string? culture)
        {
            culture ??= LocalizationManager.Instance.CurrentLanguage;
            return culture.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
        }

        public static ItemExplanation GetDebloatExplanation(string packageName, string? culture = null)
        {
            bool isKr = IsCurrentKorean(culture);

            var entry = CatalogRepository.FindAppxEntry(packageName);
            if (entry != null)
            {
                return new ItemExplanation
                {
                    Identifier = packageName,
                    DisplayName = packageName.Split('.').LastOrDefault() ?? packageName,
                    Publisher = string.IsNullOrWhiteSpace(entry.Publisher) ? "Microsoft Corporation" : entry.Publisher,
                    Category = isKr ? "Windows 기본 앱" : "Windows Built-in App",
                    RoleDescription = isKr ? entry.RoleKr : entry.RoleEn,
                    ImpactDescription = isKr ? entry.ImpactKr : entry.ImpactEn,
                    RecommendationText = isKr ? entry.RecKr : entry.RecEn,
                    RiskText = isKr ? entry.RiskKr : entry.RiskEn,
                    RiskLevel = entry.RiskLevel,
                    RecommendationCode = entry.Code,
                    IsProtected = entry.IsProtected,
                    SourceInfo = isKr ? "Veloce 내장 JSON 카탈로그" : "Veloce Embedded JSON Catalog"
                };
            }

            return new ItemExplanation
            {
                Identifier = packageName,
                DisplayName = packageName.Split('.').LastOrDefault() ?? packageName,
                Publisher = isKr ? "알 수 없음" : "Unknown",
                Category = isKr ? "기타 패키지" : "Other Package",
                RoleDescription = isKr ? "등록된 기능 정보가 없습니다. 게시자 정보를 확인하세요." : "No function metadata registered. Please check publisher.",
                ImpactDescription = isKr ? "앱이 제거되며 관련 로컬 데이터가 삭제될 수 있습니다." : "Application will be uninstalled and local data removed.",
                RecommendationText = isKr ? "확인 필요 (불확실한 경우 삭제하지 마세요)" : "Needs Review (Do not remove if uncertain)",
                RiskText = isKr ? "확인 필요" : "Needs Review",
                RiskLevel = "Unknown",
                RecommendationCode = "NeedsReview",
                IsProtected = false,
                SourceInfo = isKr ? "AppX 패키지 탐색기" : "Generic AppX Package Discovery"
            };
        }

        public static ItemExplanation GetServiceExplanation(string serviceName, string? culture = null)
        {
            bool isKr = IsCurrentKorean(culture);

            var entry = CatalogRepository.FindServiceEntry(serviceName);
            if (entry != null)
            {
                return new ItemExplanation
                {
                    Identifier = serviceName,
                    DisplayName = serviceName,
                    Publisher = string.IsNullOrWhiteSpace(entry.Publisher) ? "Microsoft Windows" : entry.Publisher,
                    Category = isKr ? "시스템 서비스" : "System Service",
                    RoleDescription = isKr ? entry.RoleKr : entry.RoleEn,
                    ImpactDescription = isKr ? entry.ImpactKr : entry.ImpactEn,
                    RecommendationText = isKr ? entry.RecKr : entry.RecEn,
                    RiskText = isKr ? entry.RiskKr : entry.RiskEn,
                    RiskLevel = entry.RiskLevel,
                    RecommendationCode = entry.Code,
                    IsProtected = entry.IsProtected,
                    SourceInfo = isKr ? "Veloce 내장 서비스 카탈로그" : "Veloce Embedded Service Catalog"
                };
            }

            return new ItemExplanation
            {
                Identifier = serviceName,
                DisplayName = serviceName,
                Publisher = isKr ? "Windows 서비스" : "Windows Service",
                Category = isKr ? "백그라운드 서비스" : "Background Service",
                RoleDescription = isKr ? "Windows 백그라운드 프로세스입니다." : "Windows background service process.",
                ImpactDescription = isKr ? "서비스 중지 시 해당 기능 및 연관 프로그램이 동작하지 않을 수 있습니다." : "Stopping may disable dependent programs and features.",
                RecommendationText = isKr ? "확인 필요 (기본 상태 유지 권장)" : "Needs Review (Keep default state)",
                RiskText = isKr ? "확인 필요" : "Needs Review",
                RiskLevel = "Unknown",
                RecommendationCode = "NeedsReview",
                IsProtected = false,
                SourceInfo = isKr ? "Windows 서비스 컨트롤러" : "Windows Service Controller"
            };
        }

        public static ItemExplanation GetStartupExplanation(string name, string? culture = null)
        {
            bool isKr = IsCurrentKorean(culture);

            var entry = CatalogRepository.FindStartupEntry(name);
            if (entry != null)
            {
                return new ItemExplanation
                {
                    Identifier = name,
                    DisplayName = name,
                    Publisher = string.IsNullOrWhiteSpace(entry.Publisher) ? (isKr ? "소프트웨어 게시자" : "Software Publisher") : entry.Publisher,
                    Category = isKr ? "시작 프로그램" : "Startup App",
                    RoleDescription = isKr ? entry.RoleKr : entry.RoleEn,
                    ImpactDescription = isKr ? entry.ImpactKr : entry.ImpactEn,
                    RecommendationText = isKr ? entry.RecKr : entry.RecEn,
                    RiskText = isKr ? entry.RiskKr : entry.RiskEn,
                    RiskLevel = entry.RiskLevel,
                    RecommendationCode = entry.Code,
                    IsProtected = entry.IsProtected,
                    SourceInfo = isKr ? "Veloce 내장 시작 프로그램 카탈로그" : "Veloce Embedded Startup Catalog"
                };
            }

            return new ItemExplanation
            {
                Identifier = name,
                DisplayName = name,
                Publisher = isKr ? "확인되지 않은 게시자" : "Unverified Publisher",
                Category = isKr ? "시작 프로그램" : "Startup App",
                RoleDescription = isKr ? "Windows 부팅 시 자동으로 시작되도록 등록된 프로그램입니다." : "Registered application that auto-starts on Windows login.",
                ImpactDescription = isKr ? "비활성화해도 삭제되지 않으며 언제든 다시 켤 수 있습니다." : "Disabling does not delete the program and can be re-enabled.",
                RecommendationText = isKr ? "선택 사항 (필요할 때만 수동 실행 권장)" : "Optional (Can be launched manually)",
                RiskText = isKr ? "낮음" : "Low",
                RiskLevel = "Low",
                RecommendationCode = "Optional",
                IsProtected = false,
                SourceInfo = isKr ? "Windows 레지스트리 / 시작 프로그램 폴더" : "Windows Registry / Startup Folder"
            };
        }

        public static ItemExplanation GetSecurityExplanation(string name, string? culture = null)
        {
            bool isKr = IsCurrentKorean(culture);

            var entry = CatalogRepository.FindSecurityEntry(name);
            if (entry != null)
            {
                return new ItemExplanation
                {
                    Identifier = name,
                    DisplayName = name,
                    Publisher = string.IsNullOrWhiteSpace(entry.Vendor) ? (isKr ? "보안/그리드 벤더" : "Security/Grid Vendor") : entry.Vendor,
                    Category = isKr ? "보안 & 그리드 모듈" : "Security & Grid Module",
                    RoleDescription = isKr ? entry.RoleKr : entry.RoleEn,
                    ImpactDescription = isKr ? entry.ImpactKr : entry.ImpactEn,
                    RecommendationText = isKr ? entry.RecKr : entry.RecEn,
                    RiskText = isKr ? entry.RiskKr : entry.RiskEn,
                    RiskLevel = entry.RiskLevel,
                    RecommendationCode = entry.Code,
                    IsProtected = false,
                    SourceInfo = isKr ? "Veloce 보안 & 그리드 카탈로그" : "Veloce Security & Grid Catalog"
                };
            }

            return new ItemExplanation
            {
                Identifier = name,
                DisplayName = name,
                Publisher = isKr ? "보안 유틸리티" : "Security Utility",
                Category = isKr ? "보안 모듈" : "Security Module",
                RoleDescription = isKr ? "웹 인증 또는 보안 관련 설치 소프트웨어입니다." : "Web security or authentication agent.",
                ImpactDescription = isKr ? "해당 웹사이트 이용 시 재설치가 필요할 수 있습니다." : "May require reinstallation on specific sites.",
                RecommendationText = isKr ? "확인 필요 (공식 제거 도구 확인)" : "Needs Review (Check official uninstaller)",
                RiskText = isKr ? "낮음" : "Low",
                RiskLevel = "Low",
                RecommendationCode = "NeedsReview",
                IsProtected = false,
                SourceInfo = isKr ? "Veloce 보안 모듈 스캐너" : "Veloce Security Module Scanner"
            };
        }
    }
}
