using System;
using System.Linq;
using Veloce.Core.Localization;

namespace Veloce.Core.Metadata;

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
    public string RiskLevel { get; set; } = "Low";
    public string RecommendationCode { get; set; } = "Keep";
    public bool IsProtected { get; set; }
    public bool CanDisableOrRemove => !IsProtected && RecommendationCode != "Protected" && RecommendationCode != "NeedsReview";
    public string SourceInfo { get; set; } = string.Empty;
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
    private static bool IsKr(string? culture) => (culture ?? LocalizationManager.Instance.CurrentLanguage).StartsWith("ko", StringComparison.OrdinalIgnoreCase);

    private static ItemExplanation Build(string id, string display, string pub, string cat, string role, string impact, string rec, string riskText, string riskLevel, string code, string source, bool isProtected = false) =>
        new() { Identifier = id, DisplayName = display, Publisher = pub, Category = cat, RoleDescription = role, ImpactDescription = impact, RecommendationText = rec, RiskText = riskText, RiskLevel = riskLevel, RecommendationCode = code, IsProtected = isProtected, SourceInfo = source };

    private static ItemExplanation FromEntry(string id, string displayName, CatalogMetadataEntry e, bool kr, string defaultPub, string category, string source) =>
        Build(id, displayName, string.IsNullOrWhiteSpace(e.Publisher) ? defaultPub : e.Publisher, category, kr ? e.RoleKr : e.RoleEn, kr ? e.ImpactKr : e.ImpactEn, kr ? e.RecKr : e.RecEn, kr ? e.RiskKr : e.RiskEn, e.RiskLevel, e.Code, source, e.IsProtected);

    public static ItemExplanation GetDebloatExplanation(string packageName, string? culture = null)
    {
        bool kr = IsKr(culture);
        string display = packageName.Split('.').LastOrDefault() ?? packageName;
        return CatalogRepository.FindAppxEntry(packageName) is { } e
            ? FromEntry(packageName, display, e, kr, "Microsoft Corporation", kr ? "Windows 기본 앱" : "Windows Built-in App", kr ? "Veloce 내장 JSON 카탈로그" : "Veloce Embedded JSON Catalog")
            : Build(packageName, display, kr ? "알 수 없음" : "Unknown", kr ? "기타 패키지" : "Other Package",
                kr ? "등록된 기능 정보가 없습니다. 게시자 정보를 확인하세요." : "No function metadata registered. Please check publisher.",
                kr ? "앱이 제거되며 관련 로컬 데이터가 삭제될 수 있습니다." : "Application will be uninstalled and local data removed.",
                kr ? "확인 필요 (불확실한 경우 삭제하지 마세요)" : "Needs Review (Do not remove if uncertain)",
                kr ? "확인 필요" : "Needs Review", "Unknown", "NeedsReview", kr ? "AppX 패키지 탐색기" : "Generic AppX Package Discovery");
    }

    public static ItemExplanation GetServiceExplanation(string serviceName, string? culture = null)
    {
        bool kr = IsKr(culture);
        bool forceProtected = Management.ProtectedServicesCatalog.IsProtected(serviceName);
        var exp = CatalogRepository.FindServiceEntry(serviceName) is { } e
            ? FromEntry(serviceName, serviceName, e, kr, "Microsoft Windows", kr ? "시스템 서비스" : "System Service", kr ? "Veloce 내장 서비스 카탈로그" : "Veloce Embedded Service Catalog")
            : Build(serviceName, serviceName, kr ? "Windows 서비스" : "Windows Service", kr ? "백그라운드 서비스" : "Background Service",
                kr ? "Windows 백그라운드 프로세스입니다." : "Windows background service process.",
                kr ? "서비스 중지 시 해당 기능 및 연관 프로그램이 동작하지 않을 수 있습니다." : "Stopping may disable dependent programs and features.",
                forceProtected ? (kr ? "보호됨 (핵심/안티치트 보호 서비스)" : "Protected (Core/Anti-cheat service)") : (kr ? "확인 필요 (기본 상태 유지 권장)" : "Needs Review (Keep default state)"),
                forceProtected ? (kr ? "높음" : "High") : (kr ? "확인 필요" : "Needs Review"),
                forceProtected ? "Protected" : "Unknown",
                forceProtected ? "Protected" : "NeedsReview",
                kr ? "Windows 서비스 컨트롤러" : "Windows Service Controller",
                isProtected: forceProtected);
        if (forceProtected)
        {
            exp.IsProtected = true;
            exp.RecommendationCode = "Protected";
            exp.RiskLevel = "Protected";
        }
        return exp;
    }

    public static ItemExplanation GetStartupExplanation(string name, string? culture = null)
    {
        bool kr = IsKr(culture);
        return CatalogRepository.FindStartupEntry(name) is { } e
            ? FromEntry(name, name, e, kr, kr ? "소프트웨어 게시자" : "Software Publisher", kr ? "시작 프로그램" : "Startup App", kr ? "Veloce 내장 시작 프로그램 카탈로그" : "Veloce Embedded Startup Catalog")
            : Build(name, name, kr ? "확인되지 않은 게시자" : "Unverified Publisher", kr ? "시작 프로그램" : "Startup App",
                kr ? "Windows 부팅 시 자동으로 시작되도록 등록된 프로그램입니다." : "Registered application that auto-starts on Windows login.",
                kr ? "비활성화해도 삭제되지 않으며 언제든 다시 켤 수 있습니다." : "Disabling does not delete the program and can be re-enabled.",
                kr ? "선택 사항 (필요할 때만 수동 실행 권장)" : "Optional (Can be launched manually)",
                kr ? "낮음" : "Low", "Low", "Optional", kr ? "Windows 레지스트리 / 시작 프로그램 폴더" : "Windows Registry / Startup Folder");
    }

    public static ItemExplanation GetSecurityExplanation(string name, string? culture = null)
    {
        bool kr = IsKr(culture);
        return CatalogRepository.FindSecurityEntry(name) is { } e
            ? Build(name, name, string.IsNullOrWhiteSpace(e.Vendor) ? (kr ? "보안/그리드 벤더" : "Security/Grid Vendor") : e.Vendor,
                kr ? "보안 & 그리드 모듈" : "Security & Grid Module", kr ? e.RoleKr : e.RoleEn, kr ? e.ImpactKr : e.ImpactEn,
                kr ? e.RecKr : e.RecEn, kr ? e.RiskKr : e.RiskEn, e.RiskLevel, e.Code, kr ? "Veloce 보안 & 그리드 카탈로그" : "Veloce Security & Grid Catalog")
            : Build(name, name, kr ? "보안 유틸리티" : "Security Utility", kr ? "보안 모듈" : "Security Module",
                kr ? "웹 인증 또는 보안 관련 설치 소프트웨어입니다." : "Web security or authentication agent.",
                kr ? "해당 웹사이트 이용 시 재설치가 필요할 수 있습니다." : "May require reinstallation on specific sites.",
                kr ? "확인 필요 (공식 제거 도구 확인)" : "Needs Review (Check official uninstaller)",
                kr ? "낮음" : "Low", "Low", "NeedsReview", kr ? "Veloce 보안 모듈 스캐너" : "Veloce Security Module Scanner");
    }
}
