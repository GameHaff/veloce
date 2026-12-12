using System;
using System.Collections.Generic;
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
    }

    public static class ExplanationMetadataRepository
    {
        // 1. Debloat AppX Packages Metadata
        private static readonly Dictionary<string, (string RoleKR, string ImpactKR, string RecKR, string RiskKR, string Code, string RiskLvl, bool Prot,
                                                string RoleEN, string ImpactEN, string RecEN, string RiskEN)> DebloatDb = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Microsoft.XboxApp"] = (
                "Xbox 콘솔 연동, 프로필 및 게임 소셜 기능을 제공합니다.",
                "Xbox 앱 및 일부 게임의 친구 목록/초대 연동 기능을 사용할 수 없습니다.",
                "선택 사항 (Xbox 소셜 기능을 사용하지 않는다면 제거 가능)",
                "낮음 (Windows 핵심 기능에 영향 없음)",
                "Optional", "Low", false,
                "Provides Xbox console integration and gaming social features.",
                "Xbox app and party chat integration will be unavailable.",
                "Optional (Can be removed if Xbox features are not used)",
                "Low (No impact on Windows core)"
            ),
            ["Microsoft.GamingApp"] = (
                "PC Game Pass 및 신규 Xbox 게임 설치/실행 런처입니다.",
                "Microsoft Store 게임 및 Game Pass 게임 관리에 제한이 발생할 수 있습니다.",
                "유지 권장 (PC Game Pass 이용자 필수)",
                "중간 (게임 패스 게임 이용 시 필요)",
                "Keep", "Medium", false,
                "Launcher for PC Game Pass and Xbox games.",
                "Managing Game Pass games will be restricted.",
                "Keep Recommended (Required for Game Pass)",
                "Medium (Needed for Xbox Store games)"
            ),
            ["Microsoft.XboxGamingOverlay"] = (
                "게임 중 Win+G를 눌러 FPS, 녹화, 오디오 믹서를 제어하는 Xbox Game Bar입니다.",
                "Win+G 게임 바 팝업 및 내장 녹화/성능 오버레이를 사용할 수 없습니다.",
                "제거 고려 (인풋렉 감소를 위해 게이머들이 주로 제거)",
                "낮음 (게임 실행 자체에는 전혀 지장 없음)",
                "RemoveConsidered", "Low", false,
                "Xbox Game Bar overlay for Win+G performance widget and recording.",
                "Win+G Game Bar and internal screen capture will be disabled.",
                "Consider Removal (Often removed by gamers to reduce input lag)",
                "Low (Games will continue to launch normally)"
            ),
            ["Microsoft.YourPhone"] = (
                "스마트폰과 Windows PC를 연동하여 문자, 알림, 사진을 공유하는 앱입니다.",
                "스마트폰-PC 연동 기능이 비활성화됩니다.",
                "제거 고려 (폰 연동을 쓰지 않는다면 제거 권장)",
                "낮음 (Windows 시스템에 영향 없음)",
                "RemoveConsidered", "Low", false,
                "Phone Link application to mirror Android/iOS notifications.",
                "Smartphone-to-PC sync will be disabled.",
                "Consider Removal (Safe to remove if phone link is unused)",
                "Low (Zero system impact)"
            ),
            ["Microsoft.ZuneMusic"] = (
                "Windows 내장 미디어 플레이어 (Groove 음악)입니다.",
                "기본 음악 재생기가 제거되며 타사 미디어 플레이어로 대체할 수 있습니다.",
                "선택 사항 (타사 플레이어 사용 시 제거 가능)",
                "낮음 (시스템 안정성에 영향 없음)",
                "Optional", "Low", false,
                "Windows built-in media and music player.",
                "Default music app will be removed; 3rd-party players can replace it.",
                "Optional (Safe to remove)",
                "Low (No stability impact)"
            ),
            ["Microsoft.ZuneVideo"] = (
                "Windows 영화 및 TV 내장 동영상 재생기입니다.",
                "기본 동영상 재생기가 제거되며 PotPlayer, VLC 등으로 대체 가능합니다.",
                "선택 사항 (타사 플레이어 사용 시 제거 가능)",
                "낮음 (시스템 안정성에 영향 없음)",
                "Optional", "Low", false,
                "Windows Movies & TV video player.",
                "Default video app will be removed.",
                "Optional (Safe to remove)",
                "Low (No stability impact)"
            ),
            ["Microsoft.BingNews"] = (
                "Microsoft 뉴스 및 피드 위젯 앱입니다.",
                "뉴스 피드 앱이 제거되며 웹 브라우저에는 영향 없습니다.",
                "제거 고려 (불필요한 백그라운드 네트워크 점유 방지)",
                "안전 (시스템에 전혀 영향 없음)",
                "RemoveConsidered", "Safe", false,
                "Microsoft News and MSN feed application.",
                "News feed app is removed with no browser impact.",
                "Consider Removal (Prevents background network usage)",
                "Safe (Zero impact)"
            ),
            ["Microsoft.BingWeather"] = (
                "Windows 기본 날씨 정보 앱입니다.",
                "작업표시줄 날씨 위젯 및 날씨 앱이 제거됩니다.",
                "선택 사항 (날씨 앱을 사용하지 않는다면 제거 가능)",
                "낮음 (시스템에 영향 없음)",
                "Optional", "Low", false,
                "Windows built-in Weather application.",
                "Weather widget and application will be removed.",
                "Optional (Safe to remove)",
                "Low (Zero impact)"
            ),
            ["Microsoft.GetHelp"] = (
                "Windows 고객 지원 및 도움말 챗봇 앱입니다.",
                "온라인 도움말 앱이 제거되며 브라우저 도움말은 유지됩니다.",
                "제거 고려 (일반 사용 시 불필요)",
                "안전 (시스템에 영향 없음)",
                "RemoveConsidered", "Safe", false,
                "Windows Get Help and support assistant.",
                "Help application is removed; web support remains.",
                "Consider Removal (Non-essential)",
                "Safe (Zero impact)"
            ),
            ["Microsoft.WindowsFeedbackHub"] = (
                "Windows 참가자 프로그램 및 피드백 전송 앱입니다.",
                "피드백 허브 앱이 제거됩니다.",
                "제거 고려 (피드백을 보내지 않는다면 제거 권장)",
                "안전 (시스템에 영향 없음)",
                "RemoveConsidered", "Safe", false,
                "Windows Insider Feedback Hub.",
                "Feedback Hub is removed.",
                "Consider Removal (Non-essential)",
                "Safe (Zero impact)"
            ),
            ["Microsoft.WindowsStore"] = (
                "Microsoft 공식 앱 스토어 및 UWP 앱 업데이트 관리자입니다.",
                "스토어 앱 설치 및 기존 스토어 앱 업데이트가 불가능해집니다.",
                "유지 권장 (시스템 필수 구성요소로 제거 차단)",
                "높음 (시스템 복구 및 앱 업데이트에 치명적)",
                "Protected", "Protected", true,
                "Official Microsoft Store and UWP package updater.",
                "Installing and updating Store applications will be broken.",
                "Keep Recommended (Protected system component)",
                "High (Essential for system updates)"
            ),
            ["Microsoft.WindowsCalculator"] = (
                "Windows 기본 계산기 앱입니다.",
                "계산기 앱이 제거됩니다.",
                "유지 권장 (편의 도구)",
                "낮음 (시스템 핵심 기능에는 영향 없음)",
                "Keep", "Low", false,
                "Built-in Windows Calculator.",
                "Calculator app will be removed.",
                "Keep Recommended (Convenience tool)",
                "Low (No core system impact)"
            ),
            ["Microsoft.WindowsTerminal"] = (
                "Windows 최신 터미널 콘솔 앱입니다.",
                "터미널 앱이 제거되며 기본 명령 프롬프트(cmd)는 유지됩니다.",
                "유지 권장 (개발 및 시스템 관리 도구)",
                "낮음 (시스템 안정성에 영향 없음)",
                "Keep", "Low", false,
                "Windows Terminal console application.",
                "Terminal app is removed; legacy cmd remains.",
                "Keep Recommended (Development & admin tool)",
                "Low (No system stability impact)"
            ),
            ["Clipchamp.Clipchamp"] = (
                "Windows 기본 동영상 편집기 앱입니다.",
                "동영상 편집 앱이 제거됩니다.",
                "제거 고려 (사용하지 않을 경우 제거 권장)",
                "안전 (시스템 영향 없음)",
                "RemoveConsidered", "Safe", false,
                "Video editing application.",
                "Clipchamp app is removed.",
                "Consider Removal (Safe to remove if unused)",
                "Safe (Zero impact)"
            ),
            ["SpotifyAB.SpotifyMusic"] = (
                "Spotify 음악 스트리밍 앱입니다.",
                "음악 스트리밍 앱이 제거됩니다.",
                "제거 고려 (사용하지 않을 경우 제거 권장)",
                "안전 (시스템 영향 없음)",
                "RemoveConsidered", "Safe", false,
                "Spotify music streaming application.",
                "Music streaming app is removed.",
                "Consider Removal (Safe to remove if unused)",
                "Safe (Zero impact)"
            )
        };

        // 2. Windows Services Metadata
        private static readonly Dictionary<string, (string RoleKR, string ImpactKR, string RecKR, string RiskKR, string Code, string RiskLvl, bool Prot,
                                                 string RoleEN, string ImpactEN, string RecEN, string RiskEN)> ServicesDb = new(StringComparer.OrdinalIgnoreCase)
        {
            ["DiagTrack"] = (
                "Windows 연결된 사용자 환경 및 텔레메트리 진단 로깅 서비스입니다.",
                "Microsoft로의 진단 데이터 전송이 중단되며 성능/디스크 I/O가 절약됩니다.",
                "비활성화 고려 (게이밍 지연 시간 감소에 효과적)",
                "안전 (Windows 정상 동작에 지장 없음)",
                "DisableConsidered", "Safe", false,
                "Connected User Experiences and Telemetry logging service.",
                "Stops telemetry reporting to Microsoft and reduces background I/O.",
                "Disable Considered (Recommended for lower gaming latency)",
                "Safe (Zero stability impact)"
            ),
            ["Spooler"] = (
                "로컬 및 네트워크 프린터 인쇄 대기열(스풀러) 관리 서비스입니다.",
                "물리 프린터 및 PDF 인쇄 기능을 사용할 수 없게 됩니다.",
                "선택 사항 (프린터를 쓰지 않는 게이밍 전용 PC라면 중지 가능)",
                "중간 (인쇄 작업 불가)",
                "Optional", "Medium", false,
                "Print Spooler service for local and network printing.",
                "Physical printing and print-to-PDF will be disabled.",
                "Optional (Can be stopped on gaming-only PCs with no printer)",
                "Medium (Breaks printing)"
            ),
            ["SysMain"] = (
                "자주 사용하는 앱을 RAM에 사전 캐싱하는 SuperFetch 서비스입니다.",
                "SSD 환경에서는 디스크 I/O가 줄어들며, RAM이 적은 시스템에서 게임 끊김이 완화될 수 있습니다.",
                "선택 사항 (NVMe SSD 사용 시 비활성화 고려 가능)",
                "낮음 (일부 앱 최초 실행 속도가 미세하게 변할 수 있음)",
                "Optional", "Low", false,
                "SuperFetch/SysMain RAM pre-caching service.",
                "Reduces background disk I/O; beneficial for NVMe SSD gaming.",
                "Optional (Can be disabled on modern NVMe drives)",
                "Low (Minor initial app launch variance)"
            ),
            ["WSearch"] = (
                "Windows 파일 검색 및 파일 탐색기 인덱싱 서비스입니다.",
                "탐색기 파일 내용 검색 속도가 다소 느려질 수 있으나 디스크 I/O가 대폭 감소합니다.",
                "선택 사항 (백그라운드 인덱싱 부하 제거 시 비활성화)",
                "낮음 (검색 기능 자체는 작동하나 인덱스 미사용)",
                "Optional", "Low", false,
                "Windows Search and file content indexing service.",
                "File content search may take longer, but reduces background disk usage.",
                "Optional (Safe to disable for lower background I/O)",
                "Low (Search still works via live crawl)"
            ),
            ["RpcSs"] = (
                "Windows 원격 프로시저 호출(RPC) 핵심 커널 브로커입니다.",
                "Windows 운영체제가 즉시 크래시되거나 부팅 불능에 빠집니다.",
                "보호됨 (절대 중지 금지)",
                "높음 (시스템 핵심 서비스)",
                "Protected", "Protected", true,
                "Remote Procedure Call core kernel broker.",
                "Windows will immediately crash or fail to boot.",
                "Protected (Never stop)",
                "High (Core system service)"
            ),
            ["EventLog"] = (
                "Windows 이벤트 로그 및 시스템 감사 서비스입니다.",
                "시스템 오류 추적 및 이벤트 기록이 중단되어 Windows가 오작동합니다.",
                "보호됨 (절대 중지 금지)",
                "높음 (시스템 핵심 서비스)",
                "Protected", "Protected", true,
                "Windows Event Log service.",
                "System logging and error diagnostics will stop working.",
                "Protected (Never stop)",
                "High (Core system service)"
            ),
            ["WinDefend"] = (
                "Microsoft Defender 바이러스 백신 실시간 보호 서비스입니다.",
                "실시간 악성코드 감시가 중단되어 시스템이 보안 위협에 노출될 수 있습니다.",
                "유지 권장 (시스템 보안 필수)",
                "높음 (타사 백신이 없을 경우 보안 취약)",
                "Protected", "Protected", true,
                "Microsoft Defender Antivirus real-time protection.",
                "Real-time malware protection will be disabled.",
                "Keep Recommended (System security)",
                "High (Vulnerable without 3rd-party antivirus)"
            ),
            ["wuauserv"] = (
                "Windows Update 업데이트 다운로드 및 설치 관리 서비스입니다.",
                "Windows 보안 패치 및 드라이버 자동 업데이트가 일시 중단됩니다.",
                "유지 권장 (게임 중 일시 중지 가능하나 영구 중지 비권장)",
                "중간 (보안 업데이트 미수신 위험)",
                "Keep", "Medium", false,
                "Windows Update download and installation manager.",
                "Security patches and driver updates will be paused.",
                "Keep Recommended (Do not permanently disable)",
                "Medium (Misses security patches)"
            )
        };

        // 3. Startup Programs Metadata
        private static readonly Dictionary<string, (string RoleKR, string ImpactKR, string RecKR, string RiskKR, string Code, string RiskLvl, bool Prot,
                                                 string RoleEN, string ImpactEN, string RecEN, string RiskEN)> StartupDb = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Discord"] = (
                "로그인 시 Discord 음성 채팅 클라이언트를 자동 실행합니다.",
                "부팅 후 직접 Discord 아이콘을 클릭하여 실행해야 합니다.",
                "비활성화 고려 (부팅 시간 및 시작 메모리 절약)",
                "안전 (필요할 때 언제든 직접 실행 가능)",
                "DisableConsidered", "Safe", false,
                "Auto-launches Discord voice and chat client on startup.",
                "Discord will only open when manually launched.",
                "Consider Disable (Saves boot time and background RAM)",
                "Safe (Launch manually anytime)"
            ),
            ["Steam"] = (
                "Windows 부팅 시 Steam 게임 클라이언트를 백그라운드에서 실행합니다.",
                "Steam이 자동으로 켜지지 않으며 게임 실행 시 자동으로 켜집니다.",
                "선택 사항 (부팅 속도 최적화 시 비활성화 권장)",
                "안전 (게임 실행 시 정상 동작)",
                "Optional", "Safe", false,
                "Auto-launches Steam client on Windows login.",
                "Steam launches only when playing a game or opened manually.",
                "Optional (Recommended to disable for faster boot)",
                "Safe (Zero negative impact)"
            ),
            ["Spotify"] = (
                "부팅 시 Spotify 음악 스트리밍 앱을 자동 시작합니다.",
                "음악을 들을 때만 직접 앱을 실행하여 메모리를 절약합니다.",
                "비활성화 고려 (불필요한 부팅 지연 방지)",
                "안전 (시스템 영향 없음)",
                "DisableConsidered", "Safe", false,
                "Auto-starts Spotify streaming music app.",
                "Spotify will only run when opened manually.",
                "Consider Disable (Prevents startup delay)",
                "Safe (Zero impact)"
            ),
            ["EpicGamesLauncher"] = (
                "부팅 시 Epic Games Store 런처를 자동 실행합니다.",
                "에픽 게임 실행 시에만 런처가 켜집니다.",
                "비활성화 고려 (부팅 속도 향상)",
                "안전 (시스템 영향 없음)",
                "DisableConsidered", "Safe", false,
                "Auto-starts Epic Games Launcher on boot.",
                "Epic Launcher will only run when requested.",
                "Consider Disable (Improves boot time)",
                "Safe (Zero impact)"
            )
        };

        // 4. Security & Grid Modules Metadata
        private static readonly Dictionary<string, (string RoleKR, string ImpactKR, string RecKR, string RiskKR, string Code, string RiskLvl, bool Prot,
                                                  string RoleEN, string ImpactEN, string RecEN, string RiskEN)> SecurityDb = new(StringComparer.OrdinalIgnoreCase)
        {
            ["AhnLab Safe Transaction"] = (
                "국내 은행/공공기관 웹사이트 이용 시 구동되는 보안 트랜잭션 에이전트입니다.",
                "삭제 시 해당 은행 웹사이트에 재접속할 때 재설치를 요구받을 수 있습니다.",
                "선택 사항 (금융 업무를 자주 보지 않는 게이밍 PC라면 공식 제거 권장)",
                "낮음 (게임 인풋렉 유발 요인, 웹 브라우징에는 영향 없음)",
                "Optional", "Low", false,
                "Online banking security and transaction agent.",
                "Banking sites may prompt to reinstall when accessed next time.",
                "Optional (Recommended to uninstall via official tool on gaming PCs)",
                "Low (Reduces background hook latency)"
            ),
            ["NAT Service"] = (
                "웹하드/P2P 사이트 이용 시 백그라운드에서 네트워크 대역폭을 공유하는 그리드 프로그램입니다.",
                "PC의 CPU 및 네트워크 대역폭이 절약되며 게임 핑(Ping) 튐 현상이 사라집니다.",
                "제거 고려 (시스템 성능을 불필요하게 갉아먹는 그리드 모듈)",
                "안전 (시스템 및 타 프로그램에 전혀 악영향 없음)",
                "RemoveConsidered", "Safe", false,
                "Grid computing agent that shares your network bandwidth for P2P downloads.",
                "Frees network bandwidth, eliminates game ping spikes, saves CPU.",
                "Consider Removal (Highly recommended to remove via uninstaller)",
                "Safe (Zero negative impact)"
            ),
            ["FGrid Service"] = (
                "파일 공유 사이트에서 설치한 백그라운드 그리드 분산 처리 서비스입니다.",
                "백그라운드 네트워크 점유가 차단되어 게임 지연 시간이 개선됩니다.",
                "제거 고려 (공식 제거 도구를 통한 즉시 삭제 권장)",
                "안전 (시스템에 전혀 영향 없음)",
                "RemoveConsidered", "Safe", false,
                "Background grid processing service from file-sharing platforms.",
                "Eliminates unwanted background uploads and network latency.",
                "Consider Removal (Strongly recommended to remove)",
                "Safe (Zero negative impact)"
            ),
            ["TouchEn nxKey"] = (
                "금융 및 관공서 키보드 입력 보안 가상화 드라이버입니다.",
                "해당 금융 사이트 재방문 시 설치 안내가 나타날 수 있습니다.",
                "선택 사항 (키보드 폴링레이트 간섭 제거를 위해 게이머 제거 선호)",
                "낮음 (공식 제거 지원)",
                "Optional", "Low", false,
                "Keyboard security and anti-keylogger plugin for financial sites.",
                "Financial sites may ask to reinstall on next visit.",
                "Optional (Removes keyboard polling rate interference)",
                "Low (Official uninstaller available)"
            )
        };

        // 5. Optimizer / System Audit Metadata (result-focused explanations)
        // Covers every optimizer registered in BoostEngine (6), every system
        // audit (3) and the unregistered MemoryOptimizer, so the optimizer
        // cards never have a missing explanation. RiskLvl maps from
        // OptimizationRiskLevel: Safe -> Low, Advanced -> Medium,
        // Experimental -> High.
        private static readonly Dictionary<string, (string RoleKR, string ImpactKR, string RecKR, string RiskKR, string Code, string RiskLvl, bool Prot,
                                                string RoleEN, string ImpactEN, string RecEN, string RiskEN)> OptimizerDb = new(StringComparer.OrdinalIgnoreCase)
        {
            ["PowerPlan"] = (
                "활성 전원 계획을 고성능 계획으로 전환합니다.",
                "게임 중 프레임이 더 안정적으로 유지되고, 전원 절약으로 인한 끊김이 줄어듭니다.",
                "유지 권장 (게임을 할 때만 적용됩니다)",
                "낮음 (언제든 이전 계획으로 복원됩니다)",
                "Keep", "Low", false,
                "Switches the active power plan to the high performance plan.",
                "Frames stay steadier during games, with fewer stutters from power saving.",
                "Keep recommended (only applies while gaming)",
                "Low (restores to the previous plan at any time)"
            ),
            ["ProcessPriority"] = (
                "실행 중인 게임 프로세스의 우선순위를 높음으로 올립니다.",
                "게임이 백그라운드 작업보다 먼저 처리되어 입력 반응이 빨라집니다.",
                "유지 권장",
                "낮음 (게임이 끝나면 원래 우선순위로 돌아갑니다)",
                "Keep", "Low", false,
                "Raises the running game process priority to High.",
                "The game is scheduled ahead of background work, so input feels more responsive.",
                "Keep recommended",
                "Low (returns to the original priority when the game ends)"
            ),
            ["GameMode"] = (
                "Windows 게임 모드를 켜고 백그라운드 녹화를 끕니다.",
                "게임에 시스템 자원이 더 집중되어 프레임이 안정되고, 불필요한 녹화로 인한 끊김이 줄어듭니다.",
                "유지 권장",
                "낮음 (원래 설정으로 복원됩니다)",
                "Keep", "Low", false,
                "Enables Windows Game Mode and turns off background recording.",
                "More system resources focus on the game, so frames stay stable and recording stutters drop.",
                "Keep recommended",
                "Low (restores to the original setting)"
            ),
            ["Registry"] = (
                "게임 중 네트워크 반응 속도를 높이는 시스템 설정을 바꿉니다.",
                "온라인 게임에서 입력이 화면에 반영되는 시간이 짧아질 수 있습니다.",
                "선택 사항 (네트워크 지연이 신경 쓰일 때 적용)",
                "중간 (관리자 권한이 필요할 수 있으며, 원래 값으로 복원됩니다)",
                "Optional", "Medium", false,
                "Changes a system setting that improves network responsiveness while gaming.",
                "Input may show up on screen faster in online games.",
                "Optional (apply when network latency bothers you)",
                "Medium (may need administrator rights; restores to the original value)"
            ),
            ["CoreParking"] = (
                "CPU 코어가 절전 상태로 들어가는 것을 막아 모든 코어를 바로 쓸 수 있게 합니다.",
                "갑작스러운 프레임 하락이 줄어들고, 게임 장면 전환 시 반응이 빨라집니다.",
                "선택 사항 (안전 게이밍 추천 프리셋에는 포함되지 않습니다)",
                "중간 (전원 계획 설정을 바꾸며, 원래 비율로 복원됩니다)",
                "Optional", "Medium", false,
                "Keeps CPU cores out of sleep states so every core is ready immediately.",
                "Sudden frame drops become rarer and scene changes respond faster.",
                "Optional (not included in the Safe Gaming Recommended preset)",
                "Medium (changes a power plan setting; restores to the original ratio)"
            ),
            ["TimerResolution"] = (
                "Windows 타이머 해상도를 0.5ms로 요청해 시간 측정 간격을 촘촘하게 만듭니다.",
                "프레임 간격이 더 고르게 유지되어 끊기는 느낌이 줄어듭니다. 다만 배터리 사용 시간이 짧아질 수 있습니다.",
                "선택 사항 (저지연 프리셋에서만 적용됩니다)",
                "높음 (Veloce를 종료하면 자동으로 해제됩니다)",
                "Optional", "High", false,
                "Requests 0.5ms Windows timer resolution for finer-grained timing.",
                "Frame pacing feels smoother, with less hitching. Battery life may shorten while active.",
                "Optional (only applies in the low-latency preset)",
                "High (released automatically when Veloce exits)"
            ),
            ["HAGS"] = (
                "하드웨어 가속 GPU 스케줄링이 켜져 있는지 확인만 합니다. 설정을 바꾸지 않습니다.",
                "켜져 있으면 GPU가 메모리를 직접 관리해 게임 반응이 좋아집니다. 꺼져 있어도 Veloce가 바꾸지 않으니 직접 설정에서 켜야 합니다.",
                "확인만 합니다 (변경하지 않습니다)",
                "낮음 (읽기만 합니다)",
                "Keep", "Low", false,
                "Only checks whether hardware-accelerated GPU scheduling is on. It changes nothing.",
                "When on, the GPU manages its memory directly and games feel more responsive. If off, Veloce leaves it alone.",
                "Check only (does not change anything)",
                "Low (read-only)"
            ),
            ["HPET"] = (
                "고정밀 이벤트 타이머의 상태를 확인만 합니다. 설정을 바꾸지 않습니다.",
                "타이머 설정에 따라 게임 프레임이 들쭉날쭉해질 수 있어, 상태만 알려드립니다.",
                "확인만 합니다 (변경하지 않습니다)",
                "높음 (변경 시 재부팅이 필요할 수 있어 직접 바꾸지 않습니다)",
                "Keep", "High", false,
                "Only checks the high precision event timer state. It changes nothing.",
                "Timer settings can make game frames uneven, so only the state is reported.",
                "Check only (does not change anything)",
                "High (changing it may need a reboot, so Veloce does not change it)"
            ),
            ["BCD"] = (
                "부팅 구성 데이터의 타이머 관련 상태를 확인만 합니다. 설정을 바꾸지 않습니다.",
                "부팅 설정이 게임 성능에 영향을 줄 수 있어, 상태만 알려드립니다.",
                "확인만 합니다 (변경하지 않습니다)",
                "높음 (변경 시 재부팅이 필요할 수 있어 직접 바꾸지 않습니다)",
                "Keep", "High", false,
                "Only checks the boot configuration data timer state. It changes nothing.",
                "Boot settings can affect game performance, so only the state is reported.",
                "Check only (does not change anything)",
                "High (changing it may need a reboot, so Veloce does not change it)"
            ),
            ["Memory"] = (
                "유휴 백그라운드 프로세스의 메모리 사용량을 정리합니다.",
                "게임에 쓸 수 있는 메모리가 늘어나 장면 전환이 부드러워질 수 있습니다.",
                "선택 사항 (현재 부스트 목록에 포함되지 않습니다)",
                "높음 (사용 중인 앱에는 영향을 주지 않습니다)",
                "Optional", "High", false,
                "Trims the memory working sets of idle background processes.",
                "More memory becomes available to the game, so scene changes can feel smoother.",
                "Optional (not currently in the boost list)",
                "High (does not affect apps in use)"
            ),
            ["GameDvr"] = (
                "Xbox Game DVR 백그라운드 녹화를 끕니다.",
                "녹화 부하가 사라져 프레임이 안정됩니다.",
                "유지 권장",
                "낮음 (원래 설정으로 복원됩니다)",
                "Keep", "Low", false,
                "Turns off Xbox Game DVR background recording.",
                "Recording overhead disappears, stabilizing frame times.",
                "Keep recommended",
                "Low (restores to the original setting)"
            ),
            ["WindowedGameFlip"] = (
                "창 모드 게임에 플립 모델 프레젠테이션을 적용합니다.",
                "창 모드에서도 전체 화면에 가까운 낮은 지연을 얻을 수 있습니다.",
                "유지 권장",
                "낮음 (원래 설정으로 복원됩니다)",
                "Keep", "Low", false,
                "Applies flip-model presentation to windowed games.",
                "Windowed mode gets near-fullscreen latency.",
                "Keep recommended",
                "Low (restores to the original setting)"
            ),
            ["MouseAcceleration"] = (
                "마우스 가속(포인터 정확도 향상)을 끕니다.",
                "마우스 이동량과 화면 이동이 일정하게 대응해 조준이 안정됩니다.",
                "게임 중 유지 권장",
                "낮음 (게임이 끝나면 원래 값으로 복원됩니다)",
                "Keep", "Low", false,
                "Turns off mouse acceleration (Enhance pointer precision).",
                "Pointer movement maps consistently, stabilizing aim.",
                "Keep recommended while gaming",
                "Low (restores when the game ends)"
            ),
            ["ProcessEcoQos"] = (
                "게임 프로세스를 EcoQoS 절전 스케줄링에서 제외합니다.",
                "게임이 효율 코어로 밀려 느려지는 일을 막습니다.",
                "유지 권장",
                "낮음 (프로세스 단위 설정입니다)",
                "Keep", "Low", false,
                "Opts the game process out of EcoQoS efficiency scheduling.",
                "Prevents the game from being parked on efficiency cores.",
                "Keep recommended",
                "Low (per-process setting)"
            ),
            ["VbsHvci"] = (
                "VBS와 메모리 무결성(HVCI) 상태를 점검합니다.",
                "켜져 있으면 보안에 유리하지만 일부 게임에서 성능 영향이 있을 수 있습니다.",
                "점검 전용 (변경하지 않음)",
                "없음 (읽기 전용)",
                "Keep", "Low", false,
                "Audits VBS and memory integrity (HVCI) status.",
                "Good for security when on; may affect performance in some games.",
                "Audit only (no change)",
                "None (read-only)"
            ),
            ["NetworkDns"] = (
                "활성 네트워크 어댑터에 승인된 DNS 프리셋과 DoH를 적용합니다.",
                "DNS 응답이 빨라지고 질의가 암호화됩니다.",
                "필요할 때만 켜기 권장",
                "낮음 (원래 DNS 설정으로 복원됩니다)",
                "Keep", "Low", false,
                "Applies an approved DNS preset with DoH to active adapters.",
                "Faster DNS answers with encrypted queries.",
                "Enable only when wanted",
                "Low (restores the original DNS configuration)"
            ),
        };

        private static bool IsCurrentKorean(string? culture)
        {
            culture ??= LocalizationManager.Instance.CurrentLanguage;
            return culture.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
        }

        public static ItemExplanation GetDebloatExplanation(string packageName, string? culture = null)
        {
            bool isKr = IsCurrentKorean(culture);

            var entry = DebloatDb.FirstOrDefault(kvp => packageName.Contains(kvp.Key, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(entry.Key))
            {
                var v = entry.Value;
                return new ItemExplanation
                {
                    Identifier = packageName,
                    DisplayName = packageName.Split('.').LastOrDefault() ?? packageName,
                    Publisher = "Microsoft Corporation",
                    Category = isKr ? "Windows 기본 앱" : "Windows Built-in App",
                    RoleDescription = isKr ? v.RoleKR : v.RoleEN,
                    ImpactDescription = isKr ? v.ImpactKR : v.ImpactEN,
                    RecommendationText = isKr ? v.RecKR : v.RecEN,
                    RiskText = isKr ? v.RiskKR : v.RiskEN,
                    RiskLevel = v.RiskLvl,
                    RecommendationCode = v.Code,
                    IsProtected = v.Prot,
                    SourceInfo = isKr ? "Veloce 검증 패키지 데이터" : "Veloce Verified Package Metadata"
                };
            }

            // Fallback for Unknown package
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

            var entry = ServicesDb.FirstOrDefault(kvp => serviceName.Equals(kvp.Key, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(entry.Key))
            {
                var v = entry.Value;
                return new ItemExplanation
                {
                    Identifier = serviceName,
                    DisplayName = serviceName,
                    Publisher = "Microsoft Windows",
                    Category = isKr ? "시스템 서비스" : "System Service",
                    RoleDescription = isKr ? v.RoleKR : v.RoleEN,
                    ImpactDescription = isKr ? v.ImpactKR : v.ImpactEN,
                    RecommendationText = isKr ? v.RecKR : v.RecEN,
                    RiskText = isKr ? v.RiskKR : v.RiskEN,
                    RiskLevel = v.RiskLvl,
                    RecommendationCode = v.Code,
                    IsProtected = v.Prot,
                    SourceInfo = isKr ? "Veloce 검증 서비스 정책" : "Veloce Verified Service Policy"
                };
            }

            // Fallback for Unknown Service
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

            var entry = StartupDb.FirstOrDefault(kvp => name.Contains(kvp.Key, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(entry.Key))
            {
                var v = entry.Value;
                return new ItemExplanation
                {
                    Identifier = name,
                    DisplayName = name,
                    Publisher = isKr ? "소프트웨어 게시자" : "Software Publisher",
                    Category = isKr ? "시작 프로그램" : "Startup App",
                    RoleDescription = isKr ? v.RoleKR : v.RoleEN,
                    ImpactDescription = isKr ? v.ImpactKR : v.ImpactEN,
                    RecommendationText = isKr ? v.RecKR : v.RecEN,
                    RiskText = isKr ? v.RiskKR : v.RiskEN,
                    RiskLevel = v.RiskLvl,
                    RecommendationCode = v.Code,
                    IsProtected = v.Prot,
                    SourceInfo = isKr ? "Veloce 검증 시작 프로그램 카탈로그" : "Veloce Verified Startup Catalog"
                };
            }

            // Fallback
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

            var entry = SecurityDb.FirstOrDefault(kvp => name.Contains(kvp.Key, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(entry.Key))
            {
                var v = entry.Value;
                return new ItemExplanation
                {
                    Identifier = name,
                    DisplayName = name,
                    Publisher = isKr ? "보안/그리드 벤더" : "Security/Grid Vendor",
                    Category = isKr ? "보안 & 그리드 모듈" : "Security & Grid Module",
                    RoleDescription = isKr ? v.RoleKR : v.RoleEN,
                    ImpactDescription = isKr ? v.ImpactKR : v.ImpactEN,
                    RecommendationText = isKr ? v.RecKR : v.RecEN,
                    RiskText = isKr ? v.RiskKR : v.RiskEN,
                    RiskLevel = v.RiskLvl,
                    RecommendationCode = v.Code,
                    IsProtected = v.Prot,
                    SourceInfo = isKr ? "Veloce 보안 & 그리드 인텔리전스" : "Veloce Security & Grid Intelligence"
                };
            }

            // Fallback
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

        /// <summary>
        /// Result-focused explanation for an optimizer or system audit, looked
        /// up by its <see cref="Veloce.Optimization.IOptimizer.Id"/> (or audit
        /// Id). Unknown ids fall back to a NeedsReview entry so the optimizer
        /// cards never render an empty explanation.
        /// </summary>
        public static ItemExplanation GetOptimizerExplanation(string optimizerId, string? culture = null)
        {
            bool isKr = IsCurrentKorean(culture);

            var entry = OptimizerDb.FirstOrDefault(kvp => optimizerId.Equals(kvp.Key, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(entry.Key))
            {
                var v = entry.Value;
                return new ItemExplanation
                {
                    Identifier = optimizerId,
                    DisplayName = optimizerId,
                    Publisher = "Veloce",
                    Category = isKr ? "시스템 최적화" : "System Optimization",
                    RoleDescription = isKr ? v.RoleKR : v.RoleEN,
                    ImpactDescription = isKr ? v.ImpactKR : v.ImpactEN,
                    RecommendationText = isKr ? v.RecKR : v.RecEN,
                    RiskText = isKr ? v.RiskKR : v.RiskEN,
                    RiskLevel = v.RiskLvl,
                    RecommendationCode = v.Code,
                    IsProtected = v.Prot,
                    SourceInfo = isKr ? "Veloce 최적화 엔진 메타데이터" : "Veloce Optimization Engine Metadata"
                };
            }

            return new ItemExplanation
            {
                Identifier = optimizerId,
                DisplayName = optimizerId,
                Publisher = "Veloce",
                Category = isKr ? "시스템 최적화" : "System Optimization",
                RoleDescription = isKr ? "이 최적화 항목에 대한 설명이 아직 등록되지 않았습니다." : "No explanation is registered for this optimizer yet.",
                ImpactDescription = isKr ? "적용 전후 체감 변화를 확인할 수 없습니다." : "The noticeable change from applying it is unknown.",
                RecommendationText = isKr ? "확인 필요" : "Needs Review",
                RiskText = isKr ? "확인 필요" : "Needs Review",
                RiskLevel = "Unknown",
                RecommendationCode = "NeedsReview",
                IsProtected = false,
                SourceInfo = isKr ? "Veloce 최적화 엔진 메타데이터" : "Veloce Optimization Engine Metadata"
            };
        }
    }
}
