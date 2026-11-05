using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace Veloce.Core.Localization
{
    public class LocalizationManager : INotifyPropertyChanged
    {
        private static LocalizationManager? _instance;
        public static LocalizationManager Instance => _instance ??= new LocalizationManager();

        public event PropertyChangedEventHandler? PropertyChanged;
        public event Action? LanguageChanged;

        private string _currentLanguage = "ko-KR";
        public string CurrentLanguage
        {
            get => _currentLanguage;
            set
            {
                if (_currentLanguage != value)
                {
                    _currentLanguage = value;
                    OnPropertyChanged(nameof(CurrentLanguage));
                    OnPropertyChanged("Item[]");
                    LanguageChanged?.Invoke();
                }
            }
        }

        public string this[string key] => GetString(key);

        private readonly Dictionary<string, Dictionary<string, string>> _strings = new(StringComparer.OrdinalIgnoreCase)
        {
            ["ko-KR"] = new(StringComparer.OrdinalIgnoreCase)
            {
                // App Branding & General
                ["App_Title"] = "VELOCE",
                ["App_Subtitle"] = "게이밍 시스템 유틸리티 v1.1.0",
                ["App_Version_Format"] = "게이밍 시스템 유틸리티 {0}",
                ["App_SafeMode_Badge"] = "⚠️ 안전 모드",
                ["App_SafeMode_Banner"] = "안전 모드 활성화됨 (Safe Mode: 백그라운드 후크 비활성)",
                ["Get_Started"] = "시작하기 ✓",
                ["Welcome_Title"] = "Veloce에 오신 것을 환영합니다",
                ["Welcome_Subtitle"] = "게임 자동 감지와 안전한 시스템 최적화를 한곳에서 관리하세요.",

                // Sidebar Groups
                ["Nav_Group_Overview"] = "개요",
                ["Nav_Group_Gaming"] = "게이밍",
                ["Nav_Group_Optimize"] = "최적화",
                ["Nav_Group_Manage"] = "관리",
                ["Nav_Group_System"] = "시스템",
                ["Nav_Group_Settings"] = "설정",

                // Navigation Views
                ["Nav_Dashboard"] = "대시보드",
                ["Nav_Boost"] = "부스트 제어",
                ["Nav_Games"] = "게임 목록",
                ["Nav_Optimizer"] = "고급 최적화",
                ["Nav_Cleaner"] = "안전 정리",
                ["Nav_Debloat"] = "기본 앱 관리",
                ["Nav_Services"] = "윈도우 서비스",
                ["Nav_Security"] = "보안 및 그리드",
                ["Nav_Startup"] = "시작 프로그램",
                ["Nav_Snapshots"] = "스냅샷 & 복원",
                ["Nav_Logs"] = "감사 로그",
                ["Nav_Settings"] = "환경 설정",

                // State Descriptions
                ["State_Idle"] = "시스템 준비 완료",
                ["State_Detecting"] = "게임 감지됨",
                ["State_Snapshotting"] = "스냅샷 생성 중...",
                ["State_Boosting"] = "부스트 적용 중...",
                ["State_BoostActive"] = "부스트 활성",
                ["State_Restoring"] = "시스템 복원 중...",
                ["State_Restored"] = "복원 완료 (준비됨)",
                ["State_Error"] = "오류 발생 (안전 복구)",
                ["State_RecoveryRequired"] = "크래시 복구 필요",

                // Dashboard Section Headers & Metrics
                ["Dash_LiveTelemetry"] = "실시간 시스템 상태",
                ["Dash_Metric_Cpu_Title"] = "CPU 사용량",
                ["Dash_Metric_Ram_Title"] = "메모리",
                ["Dash_Metric_Gpu_Title"] = "GPU 사용량",
                ["Dash_CpuUsage"] = "CPU 사용량",
                ["Dash_RamUsage"] = "메모리 점유율",
                ["Dash_GpuUsage"] = "GPU 사용량",
                ["Dash_Reversible_Badge"] = "● 복원 가능한 안전 기준",

                // Dashboard Hero
                ["Dash_Hero_CurrentGame"] = "현재 상태",
                ["Dash_Hero_NoGame"] = "게임이 실행 중이 아닙니다.",
                ["Dash_Hero_Profile"] = "프로필",
                ["Dash_Hero_Priority"] = "우선순위",
                ["Dash_Hero_PowerPlan"] = "전원 계획",
                ["Dash_NoGameDetected"] = "게임이 실행 중이 아닙니다.",
                ["Dash_GameDetected"] = "게임 감지됨",

                // Dashboard Quick Actions & Buttons
                ["Dash_QuickActions"] = "빠른 작업",
                ["Dash_BoostNow"] = "부스트 시작",
                ["Dash_BoostNow_Desc"] = "선택한 게임 프로필을 적용합니다.",
                ["Dash_Btn_BoostNow"] = "부스트 시작",
                ["Dash_Action_BoostNow"] = "부스트 시작",
                ["Dash_Action_BoostNow_Sub"] = "모든 리소스를 게임에 집중",

                ["Dash_CleanStorage"] = "안전 정리",
                ["Dash_CleanStorage_Desc"] = "불필요한 캐시 및 임시 파일 제거",
                ["Dash_Btn_Clean"] = "안전 정리",
                ["Dash_Action_CleanStorage"] = "안전 정리",
                ["Dash_Action_CleanStorage_Sub"] = "안전한 임시 파일과 캐시를 정리합니다.",

                ["Dash_RestoreBaseline"] = "시스템 복원",
                ["Dash_RestoreBaseline_Desc"] = "최적화 전 상태로 안전하게 롤백",
                ["Dash_Btn_Restore"] = "시스템 복원",
                ["Dash_Action_RestoreBaseline"] = "시스템 복원",
                ["Dash_Action_RestoreBaseline_Sub"] = "저장된 시스템 상태를 복원합니다.",

                // Dashboard Activity
                ["Dash_RecentActivity"] = "최근 활동",
                ["Dash_Activity_Empty"] = "아직 기록된 활동이 없습니다.",

                // Common Labels
                ["Common_LastUpdated"] = "마지막 검사: {0}",
                ["Common_LastCheckedLabel"] = "마지막 검사: ",
                ["Common_DetailBtn"] = "자세히",
                ["Common_SelectAll"] = "전체 선택",
                ["Common_DeselectAll"] = "전체 해제",
                ["Common_SelectedSize"] = "선택된 정리 용량",
                ["Common_SelectedSizeLabel"] = "선택된 정리 용량: ",
                ["Common_Publisher"] = "게시자: {0}",
                ["Common_SourceInfo"] = "정보 출처: {0}",
                ["Common_Risk"] = "위험도: {0}",
                ["Common_Grade"] = "등급: {0}",
                ["Common_Success"] = "성공",
                ["Common_Failed"] = "실패",
                ["Common_Warning"] = "경고",
                ["Common_Error"] = "오류",
                ["Common_Refresh"] = "새로고침",
                ["Common_Close"] = "닫기",
                ["Games_DeleteProfile"] = "게임 프로필 삭제",
                ["Common_Apply"] = "적용",
                ["Common_Restore"] = "복원",
                ["Common_Save"] = "저장",
                ["Common_Cancel"] = "취소",
                ["Common_Retry"] = "다시 시도",
                ["Common_Loading"] = "불러오는 중...",
                ["Common_Scanning"] = "검사 중...",
                ["Common_Cleaning"] = "정리 중...",
                ["Common_NoData"] = "데이터가 없습니다.",
                ["Common_NoResults"] = "검색 결과가 없습니다.",

                // Drawer
                ["Drawer_RoleTitle"] = "💡 무슨 역할을 하나요?",
                ["Drawer_ImpactTitle"] = "⚠️ 끄거나 삭제하면 어떻게 되나요?",
                ["Drawer_RecTitle"] = "🎯 꺼도 / 삭제해도 되나요?",
                ["Drawer_Close"] = "상세 정보 닫기",

                // Recovery Banner
                ["Recovery_Banner_Title"] = "⚠️ 비정상 종료된 최적화 세션 감지됨",
                ["Recovery_Banner_Desc"] = "이전 게임 세션이 비정상 종료되었습니다. [복원 실행] 버튼을 눌러 시스템 설정을 원래 상태로 되돌리세요.",
                ["Recovery_Btn_Restore"] = "지금 베이스라인 복원 🔄",
                ["Err_SafeguardNotice"] = "안전 보장 안내: 시스템 베이스라인이 안전하게 보존되었습니다.",
                ["Btn_Dismiss"] = "닫기",

                // Priorities
                ["Priority_High"] = "높음",
                ["Priority_AboveNormal"] = "보통 이상",
                ["Priority_Normal"] = "보통",
                ["Priority_Low"] = "낮음",
                ["Priority_RealTime"] = "실시간",

                // Power Plans
                ["PowerPlan_High"] = "고성능",
                ["PowerPlan_Balanced"] = "균형 조정",
                ["PowerPlan_PowerSaver"] = "절전",
                ["PowerPlan_Ultimate"] = "최고 성능",

                // Profiles
                ["Profile_Gaming"] = "게이밍",
                ["Profile_Competitive"] = "e스포츠",
                ["Profile_Safe"] = "안전 모드",
                ["Profile_Balanced"] = "균형",
                ["Profile_Aggressive"] = "공격적",
                ["Profile_Experimental"] = "실험적",
                ["Profile_Safe_Desc"] = "위험도 '안전' 항목만 적용합니다. 시스템 변경이 가장 적습니다.",
                ["Profile_Balanced_Desc"] = "'안전'과 '고급' 항목까지 적용합니다. '실험적' 항목은 제외합니다.",
                ["Profile_Gaming_Desc"] = "켜 둔 모든 항목을 적용합니다. '실험적' 항목도 포함됩니다.",
                ["Profile_Aggressive_Desc"] = "켜 둔 모든 항목을 적용합니다. '실험적' 항목도 포함됩니다.",
                ["Profile_Experimental_Desc"] = "켜 둔 모든 항목을 적용합니다. '실험적' 항목도 포함됩니다.",

                // Games View
                ["Games_Title"] = "내 게임 카탈로그",
                ["Games_ScanBtn"] = "🔍 게임 자동 검색",
                ["Games_CancelScanBtn"] = "검색 취소",
                ["Games_AddGame"] = "➕ 직접 등록",
                ["Games_Filter_All"] = "전체",
                ["Games_Filter_Auto"] = "자동 검색됨",
                ["Games_Filter_Manual"] = "직접 추가",
                ["Games_Filter_Missing"] = "실행 파일 없음",
                ["Games_AutoBoost"] = "자동 부스트",
                ["Games_AutoBoost_Toggle"] = "자동 부스트",
                ["Games_Profile_Label"] = "프로필",
                ["Games_Priority_Label"] = "우선순위",
                ["Games_Path_Label"] = "경로",
                ["Games_Launcher_Label"] = "런처",
                ["Games_Search_Placeholder"] = "게임 검색...",
                ["Games_Empty_Title"] = "등록된 게임이 없습니다.",
                ["Games_Empty_Desc"] = "[게임 자동 검색] 버튼을 누르면 PC에 설치된 게임을 자동으로 찾아냅니다.",

                // Boost View
                ["Boost_Title"] = "수동 부스트 & 게임 엔진 제어",
                ["Boost_HeaderTitle"] = "게임 부스트",
                ["Boost_HeaderSubtitle"] = "부스트할 때 무엇을 바꿀지 고르고, 지금 상태와 마지막 결과를 확인합니다. 복원하면 부스트 전 상태로 돌아갑니다.",
                ["Boost_SelectGame"] = "대상 게임 선택",
                ["Boost_ProfileSelect"] = "최적화 프로필 선택",
                ["Boost_ApplyBtn"] = "⚡ 부스트 수동 적용",
                ["Boost_ExecuteBtn"] = "⚡ 부스트 실행",
                ["Boost_RestoreBtn"] = "🔄 베이스라인 복원",
                ["Boost_Results_Title"] = "적용된 최적화 상세 내역",
                ["Boost_ResultsTitle"] = "적용된 최적화 상세 내역",
                ["Boost_Status_Title"] = "현재 상태",
                ["Boost_State_Label"] = "상태: ",
                ["Boost_Target_Label"] = "대상: ",
                ["Boost_Target_System"] = "전체 시스템 (실행 중인 게임 없음)",
                ["Boost_Target_SystemShort"] = "전체 시스템",
                ["Boost_Profile_Title"] = "부스트 프로필",
                ["Boost_Profile_Sub"] = "실행 중인 게임이 없을 때 수동 부스트에 쓰는 프로필입니다. 게임별 프로필은 게임 목록에서 바꿀 수 있습니다.",
                ["Boost_Profile_ActiveGameNote"] = "지금은 실행 중인 게임 '{0}'의 프로필({1})이 적용됩니다.",
                ["Boost_Plan_Title"] = "부스트할 때 적용할 항목",
                ["Boost_Plan_Summary"] = "{0}개 적용 · {1}개 건너뜀",
                ["Boost_Plan_RefreshValues"] = "현재 값 확인",
                ["Boost_Plan_CurrentLabel"] = "현재 값: ",
                ["Boost_Plan_State_Apply"] = "적용 예정",
                ["Boost_Plan_State_Disabled"] = "꺼짐",
                ["Boost_Plan_State_Profile"] = "이 프로필에서는 제외",
                ["Boost_Plan_NotLoaded"] = "최적화 엔진을 준비하는 중입니다...",
                ["Boost_Plan_PriorityPerGame"] = "게임이 실행될 때 게임 프로세스에만 적용",
                ["Boost_Plan_ValueUnknown"] = "확인할 수 없음",
                ["Boost_LastTitle"] = "마지막 부스트 결과",
                ["Boost_LastSummary"] = "{0:yyyy-MM-dd HH:mm} · {1} · {2} 프로필 · 적용 {3} · 건너뜀 {4} · 실패 {5}",
                ["Boost_Empty"] = "아직 부스트 기록이 없습니다. '부스트 실행'을 누르거나 자동 부스트가 켜진 게임을 실행하면 결과가 여기에 표시됩니다.",
                ["Risk_Safe"] = "안전",
                ["Risk_Advanced"] = "고급",
                ["Risk_Experimental"] = "실험적",
                ["Settings_PowerPlan_Title"] = "전원 계획 변경",
                ["Settings_PowerPlan_Desc"] = "부스트 중에는 고성능 전원 계획으로 바꾸고, 복원할 때 원래 계획으로 되돌립니다.",
                ["Games_ProfileLabel"] = "프로필: ",
                ["Games_ProfileCycle"] = "게임 부스트 프로필 바꾸기 (안전 → 균형 → 게이밍)",

                // Optimizers View & Names
                ["Opt_Title"] = "고급 시스템 최적화 엔진",
                ["Opt_Subtitle"] = "시스템 커널, 네트워크, 타이머 해상도 등 고급 시스템 설정을 관리합니다.",
                ["Opt_Safe_Category"] = "안전 최적화 (SAFE)",
                ["Opt_Advanced_Category"] = "고급 최적화 (ADVANCED)",
                ["Opt_Experimental_Category"] = "실험적 튜닝 (EXPERIMENTAL)",
                ["Opt_Btn_Apply"] = "적용",
                ["Opt_Btn_Restore"] = "복원",
                ["Opt_Status_Success"] = "적용 완료",
                ["Opt_Status_Restored"] = "복원 완료",
                ["Opt_Status_Failed"] = "실패",
                ["Opt_Status_Skipped"] = "건너뜀",
                ["Opt_RebootRequired"] = "재부팅 필요",

                ["Opt_CoreParking"] = "CPU 코어 파킹 (Core Parking)",
                ["Opt_CoreParking_Desc"] = "코어가 절전 모드로 들어가는 것을 방지하여 지연 시간을 줄입니다.",
                ["Opt_HAGS"] = "하드웨어 가속 GPU 스케줄링 (HAGS)",
                ["Opt_HAGS_Desc"] = "GPU가 메모리를 직접 관리하여 성능과 응답성을 향상시킵니다.",
                ["Opt_TimerResolution"] = "타이머 해상도 최적화 (0.5ms)",
                ["Opt_TimerResolution_Desc"] = "Windows 타이머 해상도를 최대화하여 마이크로 스터터링을 줄입니다.",
                ["Opt_HPET"] = "고정밀 이벤트 타이머 (HPET) 상태 점검",
                ["Opt_HPET_Desc"] = "HPET 상태를 점검하여 오버헤드와 프레임 드롭을 방지합니다.",
                ["Opt_BCD"] = "부팅 구성 데이터 (BCD) 점검",
                ["Opt_BCD_Desc"] = "동적 틱 상태를 점검하여 시스템 안정성을 확인합니다.",
                ["Opt_Registry"] = "네트워크 및 시스템 레지스트리 최적화",
                ["Opt_Registry_Desc"] = "Nagle 알고리즘 비활성화 및 시스템 응답성을 향상시킵니다.",
                ["Opt_GameMode"] = "Windows 게임 모드 / DVR 최적화",
                ["Opt_GameMode_Desc"] = "백그라운드 녹화(DVR)를 끄고 Windows 게임 모드를 활성화합니다.",
                ["Opt_PowerPlan"] = "전원 계획 최적화",
                ["Opt_PowerPlan_Desc"] = "게임 세션 중 Windows 전원 구성을 고성능 계획으로 전환합니다.",
                ["Opt_ProcessPriority"] = "게임 프로세스 우선순위 최적화",
                ["Opt_ProcessPriority_Desc"] = "게임 프로세스의 스케줄링 우선순위를 높음으로 상향합니다.",
                ["Opt_Timer"] = "고정밀 타이머 해상도",
                ["Opt_Timer_Desc"] = "정밀한 프레임타임을 위해 0.5ms 고정밀 커널 타이머를 요청합니다.",

                // Cleaner View
                ["Cleaner_Title"] = "안전 저장공간 클리너",
                ["Cleaner_HeaderSub"] = "불필요한 임시 파일, 셰이더 캐시, 브라우저 캐시를 안전하게 정리합니다.",
                ["Cleaner_SafeGuarantee_Banner"] = "안전 보장: 개인 파일, 게임 저장 데이터 및 레지스트리는 절대 삭제되지 않습니다.",
                ["Cleaner_StorageToClean"] = "정리 대상 저장공간",
                ["Cleaner_CategoryBreakdown"] = "카테고리별 분석 내역",
                ["Cleaner_Btn_Scan"] = "🔍 정리 항목 분석",
                ["Cleaner_Btn_Clean"] = "🧹 선택 항목 안전 정리",
                ["Cleaner_Scanning"] = "스캔 진행 중...",
                ["Cleaner_Cleaning"] = "정리 진행 중...",
                ["Cleaner_Ready"] = "스캔 완료. 정리할 항목을 확인하세요.",
                ["Cleaner_NothingToClean"] = "정리할 임시 파일이 없습니다. 시스템이 깨끗합니다!",
                ["Cleaner_CleanComplete"] = "정리 완료! {0:N0} MB 공간이 확보되었습니다.",
                ["Cleaner_Item_UserTemp"] = "사용자 임시 파일",
                ["Cleaner_Item_WinTemp"] = "Windows 임시 파일",
                ["Cleaner_Item_Shader"] = "셰이더 캐시",
                ["Cleaner_Item_Recycle"] = "휴지통",

                // Debloat (기본 앱 관리) View
                ["Debloat_Title"] = "기본 앱 관리",
                ["Debloat_Subtitle"] = "Windows 기본 앱 및 선택적 패키지를 확인하고 안전하게 관리합니다.",
                ["Debloat_ScanBtn"] = "기본 앱 검색",
                ["Debloat_RemoveBtn"] = "제거",
                ["Debloat_Safe_Tab"] = "안전 삭제 가능",
                ["Debloat_Caution_Tab"] = "주의 필요",
                ["Debloat_Status_Ready"] = "검색 완료",
                ["Debloat_Status_Removed"] = "제거 완료",
                ["Debloat_SearchPlaceholder"] = "기본 앱 이름 또는 게시자 검색...",
                ["Debloat_SearchResults"] = "검색 결과 {0}개",
                ["Debloat_NoResults"] = "검색 결과가 없습니다.",
                ["Debloat_Filter_All"] = "전체",
                ["Debloat_Filter_Keep"] = "유지 권장",
                ["Debloat_Filter_Optional"] = "선택 사항",
                ["Debloat_Filter_Removal"] = "제거 고려",
                ["Debloat_Filter_Review"] = "확인 필요",
                ["Debloat_Filter_Protected"] = "보호됨",
                ["Debloat_AppInfo"] = "기본 앱 정보",
                ["Debloat_Status_Unknown_Detail"] = "충분한 정보를 확인하지 못했습니다. 제거를 권장하지 않습니다.",

                // Services View
                ["Services_Title"] = "Windows 백그라운드 서비스 최적화",
                ["Services_Subtitle"] = "실행 중인 서비스와 기능을 확인하고 필요할 때만 직접 관리할 수 있습니다.",
                ["Services_ScanBtn"] = "🔍 서비스 상태 분석",
                ["Services_SearchPlaceholder"] = "서비스 이름 또는 설명 검색...",
                ["Services_Filter_Running"] = "실행 중",
                ["Services_Filter_Stopped"] = "중지됨",
                ["Services_Filter_Optimizable"] = "관리 가능",
                ["Services_Btn_Disable"] = "서비스 비활성화",
                ["Services_Btn_Restore"] = "기본값 복원",
                ["Services_Btn_Stop"] = "중지",
                ["Services_Btn_Start"] = "시작",
                ["Services_Category_Telemetry"] = "진단 및 원격 측정",
                ["Services_Category_Gaming"] = "게이밍에 불필요한 서비스",

                // Startup View
                ["Startup_Title"] = "시작 프로그램 최적화",
                ["Startup_Subtitle"] = "부팅 시 자동 실행되는 앱의 기능과 영향도를 확인하고 안전하게 관리합니다.",
                ["Startup_ScanBtn"] = "🔍 시작 프로그램 검색",
                ["Startup_SearchPlaceholder"] = "프로그램 이름 또는 경로 검색...",
                ["Startup_Filter_Enabled"] = "활성화",
                ["Startup_Filter_Disabled"] = "비활성화",
                ["Startup_Btn_Refresh"] = "새로고침",
                ["Startup_Btn_Toggle"] = "상태 전환",

                // Security View
                ["Security_Title"] = "보안 모듈 및 그리드 검사",
                ["Security_Subtitle"] = "시스템에 설치된 그리드 소프트웨어 및 보안 유틸리티를 점검합니다.",
                ["Security_ScanBtn"] = "🔍 보안 항목 점검",
                ["Security_VerifyBtn"] = "무결성 검사",
                ["Security_Btn_Scan"] = "검사 시작",
                ["Security_Btn_Uninstall"] = "제거 프로그램 실행",
                ["Security_UninstallBtn"] = "제거 프로그램 실행",

                // Snapshots View
                ["Snapshots_Title"] = "시스템 스냅샷 & 롤백 타임라인",
                ["Snapshots_Subtitle"] = "게임 최적화 전후 시스템 상태 복원 지점을 확인하고 언제든 롤백할 수 있습니다.",
                ["Snapshots_Btn_Restore"] = "복원 지점 적용",
                ["Snapshots_RestoreBtn"] = "선택 지점 복원",
                ["Snapshots_Btn_RestoreAll"] = "전체 복원",
                ["Snapshots_RestoreAllBtn"] = "전체 복원",
                ["Snapshots_Empty_Title"] = "저장된 스냅샷이 없습니다.",
                ["Snapshots_Empty_Desc"] = "게임 최적화 적용 시 자동으로 안전 스냅샷이 생성됩니다.",

                // Logs View
                ["Logs_Title"] = "시스템 감사 및 작업 로그",
                ["Logs_Subtitle"] = "Veloce가 실행한 모든 시스템 변경 및 최적화 내역을 투명하게 기록합니다.",
                ["Logs_Btn_Refresh"] = "새로고침",
                ["Logs_ClearBtn"] = "로그 지우기",
                ["Logs_Btn_Clear"] = "로그 지우기",
                ["Logs_ExportBtn"] = "로그 내보내기",
                ["Logs_Btn_Export"] = "로그 내보내기",

                // Settings View
                ["Settings_Title"] = "환경 설정",
                ["Settings_Subtitle"] = "자동 실행, 부스트 트리거, 디스플레이 언어 및 백업 설정을 구성합니다.",
                ["Settings_General"] = "일반 설정",
                ["Settings_AutoStart"] = "Windows 시작 시 자동 실행",
                ["Settings_StartMinimized"] = "시스템 트레이로 최소화 시작",
                ["Settings_Gaming"] = "게이밍 및 자동화",
                ["Settings_Section_Gaming"] = "게이밍 및 자동화",
                ["Settings_Section_Optimizers"] = "최적화 엔진 옵션",
                ["Settings_Section_Language"] = "언어 및 인터페이스",
                ["Settings_AutoBoost"] = "게임 실행 시 자동 부스트 적용",
                ["Settings_AutoBoost_Desc"] = "등록된 게임이 실행되면 별도 조작 없이 자동으로 최적화 프로필을 적용합니다.",
                ["Settings_AutoRestore"] = "게임 종료 시 자동 복원",
                ["Settings_AutoRestore_Desc"] = "게임이 종료되면 변경된 시스템 설정을 원래 기준 상태로 자동 롤백합니다.",
                ["Settings_Notifications"] = "시스템 알림 표시",
                ["Settings_Notifications_Desc"] = "부스트 및 복원 진행 시 알림 메시지를 표시합니다.",
                ["Settings_LanguageTheme"] = "언어 및 테마",
                ["Settings_Language"] = "표시 언어",
                ["Settings_LanguageChoice"] = "디스플레이 언어 선택",
                ["Settings_LanguageChoice_Sub"] = "기본 표시 언어(한국어 / English)를 선택합니다.",
                ["Settings_Lang_KR"] = "한국어 (기본)",
                ["Settings_Lang_EN"] = "English",
                ["Settings_Theme_Title"] = "앱 테마",
                ["Settings_Theme_Sub"] = "다크, 라이트 또는 시스템 테마를 선택하세요.",
                ["Settings_AdvOpt_Title"] = "고급 최적화 엔진",
                ["Settings_AdvOpt_Sub"] = "시스템 코어 레벨의 성능 튜닝을 활성화합니다.",
                ["Settings_CoreParking_Title"] = "CPU 코어 파킹 최적화",
                ["Settings_CoreParking_Desc"] = "게임 중 모든 CPU 코어를 활성 상태로 유지합니다.",
                ["Settings_Timer_Title"] = "타이머 해상도 최적화 (0.5ms)",
                ["Settings_Timer_Desc"] = "지연 시간을 줄이기 위해 커널 스케줄러 타이머를 최소화합니다.",
                ["Settings_Priority_Title"] = "프로세스 우선순위 최적화",
                ["Settings_Priority_Desc"] = "실행 중인 게임의 우선순위를 '높음'으로 설정합니다.",
                ["Settings_Btn_Save"] = "설정 저장",
                ["Settings_SaveBtn"] = "설정 저장",
                ["Settings_SavedNotice"] = "설정이 성공적으로 저장되었습니다.",

                // Dialogs & Messages
                ["Dialog_Error_Title"] = "오류",
                ["Dialog_Success_Title"] = "완료",
                ["Dialog_Confirm_Title"] = "확인",
                ["Dialog_Confirm_Text"] = "계속 진행하시겠습니까?",
                ["Dialog_NoSelection_Title"] = "선택된 항목 없음",
                ["Dialog_NoSelection_Text"] = "정리할 항목을 1개 이상 선택해 주세요.",
                ["Dialog_OpSuccess_Text"] = "작업이 성공적으로 완료되었습니다.",
                ["Dialog_OpFailed_Text"] = "작업 실행 중 오류가 발생했습니다.",
                ["Dialog_AdminRequired_Text"] = "관리자 권한이 필요합니다.",
                ["Dialog_RebootRequired_Text"] = "변경 사항을 적용하려면 재부팅이 필요합니다.",

                // Backward-compatible Aliases
                ["Clean_ScanBtn"] = "🔍 정리 항목 분석",
                ["Clean_CleanBtn"] = "🧹 선택 항목 안전 정리",
                ["Clean_ProtectedTitle"] = "안전 보장 항목",
                ["Debloat_KeepBadge"] = "유지 권장",
                ["Svc_ScanBtn"] = "🔍 서비스 상태 분석",
                ["Svc_ProtectedBadge"] = "Windows 필수",
                ["Sec_ScanBtn"] = "🔍 보안 항목 점검",
                ["Sec_UninstallBtn"] = "제거 프로그램 실행",
                ["Startup_Toggle"] = "상태 전환",
                ["Snap_RestoreBtn"] = "복원 지점 적용",
                ["Snap_RestoreAllBtn"] = "전체 복원",
                ["Logs_RefreshBtn"] = "새로고침",
                ["Set_Language"] = "표시 언어",
                ["Set_AutoBoost"] = "자동 부스트",
                ["Set_AutoRestore"] = "자동 복원",
                ["Set_SaveBtn"] = "설정 저장",

                // Tray, banners, notifications & settings
                ["Settings_AutoStart_Desc"] = "PC에 로그인하면 Veloce가 트레이에서 자동으로 실행되어 게임을 감시합니다.",
                ["Settings_StartMinimized_Desc"] = "실행 시 창을 띄우지 않고 시스템 트레이에서 대기합니다.",
                ["Settings_CloseToTray"] = "닫기 버튼 클릭 시 트레이로 최소화",
                ["Settings_CloseToTray_Desc"] = "창을 닫아도 백그라운드에서 게임 감지를 계속합니다. 완전 종료는 트레이 메뉴에서 할 수 있습니다.",
                ["Settings_GameMode_Title"] = "Windows 게임 모드 활성화",
                ["Settings_GameMode_Desc"] = "부스트 중 Windows 게임 모드를 켜고 종료 시 원래 값으로 되돌립니다.",
                ["Settings_Registry_Title"] = "멀티미디어 스케줄러 응답성 최적화",
                ["Settings_Registry_Desc"] = "백그라운드 멀티미디어 예약 비율을 0으로 낮춰 게임에 CPU 시간을 우선 배정합니다.",
                ["Banner_Recovery_Title"] = "이전 세션의 최적화가 복원되지 않았습니다",
                ["Banner_Recovery_Desc"] = "Veloce가 비정상 종료되어 일부 시스템 설정이 부스트 상태로 남아 있을 수 있습니다.",
                ["Banner_Recovery_Btn"] = "지금 복원",
                ["Common_Working"] = "처리 중...",
                ["Tray_Open"] = "Veloce 열기",
                ["Tray_Boost"] = "지금 부스트",
                ["Tray_Restore"] = "시스템 복원",
                ["Tray_Exit"] = "종료",
                ["Tray_RunningInBackground"] = "Veloce가 트레이에서 계속 실행 중입니다.",
                ["Notify_BoostApplied"] = "{0} 부스트 적용됨 ({1}개 항목 변경)",
                ["Notify_BoostFailed"] = "{0} 부스트 실패 - 변경 사항이 자동으로 롤백되었습니다.",
                ["Notify_Restored"] = "{0} 종료 - 시스템 설정이 복원되었습니다.",
                ["Debloat_ResultCount"] = "{0}개 항목",
                ["Debloat_Removing"] = "제거 중: {0}",
                ["Games_ScanProgress"] = "{0} 검색 중... ({1}개 발견)",
                ["Games_ScanComplete"] = "검색 완료: {0}개 게임 확인",
                ["Games_ScanCancelled"] = "검색이 취소되었습니다.",
                ["Games_ScanError"] = "검색 오류: {0}",
                ["Err_Boost_Title"] = "부스트 오류",
                ["Err_Restore_Title"] = "복원 오류",
                ["Err_Service_Title"] = "서비스 제어 오류",
                ["Err_Startup_Title"] = "시작 프로그램 변경 오류",
                ["Err_Debloat_Title"] = "앱 제거 실패",
                ["Err_Debloat_Desc"] = "패키지를 제거하지 못했습니다: {0}",
                ["Err_Restore_Partial"] = "일부 항목을 복원하지 못했습니다. 감사 로그를 확인하세요.",
                ["Drawer_Error_Desc"] = "항목 정보를 불러오지 못했습니다.",
                ["Drawer_PublisherLabel"] = "게시자: ",
                ["Drawer_RiskLabel"] = "위험도: ",
                ["Drawer_GradeLabel"] = "등급: ",
                ["Drawer_SourceLabel"] = "정보 출처: ",
                ["App_VersionLabel"] = "게이밍 시스템 유틸리티 ",
                ["Games_Subtitle_Default"] = "런처 자동 검색과 직접 등록한 게임 프로필을 관리합니다.",
                ["Logs_OpenFolderBtn"] = "로그 폴더 열기",
            },

            ["en-US"] = new(StringComparer.OrdinalIgnoreCase)
            {
                // App Branding & General
                ["App_Title"] = "VELOCE",
                ["App_Subtitle"] = "Gaming System Utility v1.1.0",
                ["App_Version_Format"] = "Gaming System Utility {0}",
                ["App_SafeMode_Badge"] = "⚠️ SAFE MODE",
                ["App_SafeMode_Banner"] = "Safe Mode Active (Background hooks and tweaks disabled)",
                ["Get_Started"] = "Get Started ✓",
                ["Welcome_Title"] = "Welcome to Veloce",
                ["Welcome_Subtitle"] = "Automatically detect games and manage system optimization safely.",

                // Sidebar Groups
                ["Nav_Group_Overview"] = "OVERVIEW",
                ["Nav_Group_Gaming"] = "GAMING",
                ["Nav_Group_Optimize"] = "OPTIMIZE",
                ["Nav_Group_Manage"] = "MANAGE",
                ["Nav_Group_System"] = "SYSTEM",
                ["Nav_Group_Settings"] = "SETTINGS",

                // Navigation Views
                ["Nav_Dashboard"] = "Dashboard",
                ["Nav_Boost"] = "Boost Control",
                ["Nav_Games"] = "Games Catalog",
                ["Nav_Optimizer"] = "Optimizer",
                ["Nav_Cleaner"] = "Storage Cleaner",
                ["Nav_Debloat"] = "App Management",
                ["Nav_Services"] = "Windows Services",
                ["Nav_Security"] = "Security Grid",
                ["Nav_Startup"] = "Startup Apps",
                ["Nav_Snapshots"] = "Snapshots & Rollback",
                ["Nav_Logs"] = "Audit Logs",
                ["Nav_Settings"] = "Settings",

                // State Descriptions
                ["State_Idle"] = "System Ready",
                ["State_Detecting"] = "Game Detected",
                ["State_Snapshotting"] = "Creating Snapshot...",
                ["State_Boosting"] = "Applying Boost...",
                ["State_BoostActive"] = "Boost Active",
                ["State_Restoring"] = "Restoring Baseline...",
                ["State_Restored"] = "Baseline Restored",
                ["State_Error"] = "Error (Safe Recovery)",
                ["State_RecoveryRequired"] = "Crash Recovery Required",

                // Dashboard Section Headers & Metrics
                ["Dash_LiveTelemetry"] = "Live System Telemetry",
                ["Dash_Metric_Cpu_Title"] = "CPU LOAD",
                ["Dash_Metric_Ram_Title"] = "MEMORY",
                ["Dash_Metric_Gpu_Title"] = "GPU LOAD",
                ["Dash_CpuUsage"] = "CPU Usage",
                ["Dash_RamUsage"] = "Memory Usage",
                ["Dash_GpuUsage"] = "GPU Load",
                ["Dash_Reversible_Badge"] = "● Reversible Baseline",

                // Dashboard Hero
                ["Dash_Hero_CurrentGame"] = "CURRENT STATUS",
                ["Dash_Hero_NoGame"] = "No game running.",
                ["Dash_Hero_Profile"] = "Profile",
                ["Dash_Hero_Priority"] = "Priority",
                ["Dash_Hero_PowerPlan"] = "Power Plan",
                ["Dash_NoGameDetected"] = "No game running.",
                ["Dash_GameDetected"] = "Game Detected",

                // Dashboard Quick Actions & Buttons
                ["Dash_QuickActions"] = "QUICK ACTIONS",
                ["Dash_BoostNow"] = "Boost Now",
                ["Dash_BoostNow_Desc"] = "Apply the selected gaming profile.",
                ["Dash_Btn_BoostNow"] = "Boost Now",
                ["Dash_Action_BoostNow"] = "Boost Now",
                ["Dash_Action_BoostNow_Sub"] = "Focus all resources on gaming",

                ["Dash_CleanStorage"] = "Clean Storage",
                ["Dash_CleanStorage_Desc"] = "Remove unnecessary cache and temp files",
                ["Dash_Btn_Clean"] = "Clean Storage",
                ["Dash_Action_CleanStorage"] = "Clean Storage",
                ["Dash_Action_CleanStorage_Sub"] = "Scan and clean safe temporary files.",

                ["Dash_RestoreBaseline"] = "Restore System",
                ["Dash_RestoreBaseline_Desc"] = "Safely rollback to pre-optimization state",
                ["Dash_Btn_Restore"] = "Restore System",
                ["Dash_Action_RestoreBaseline"] = "Restore System",
                ["Dash_Action_RestoreBaseline_Sub"] = "Restore the saved system state.",

                // Dashboard Activity
                ["Dash_RecentActivity"] = "RECENT ACTIVITY",
                ["Dash_Activity_Empty"] = "No recent activity.",

                // Common Labels
                ["Common_LastUpdated"] = "Last checked: {0}",
                ["Common_LastCheckedLabel"] = "Last checked: ",
                ["Common_DetailBtn"] = "Details",
                ["Common_SelectAll"] = "Select All",
                ["Common_DeselectAll"] = "Deselect All",
                ["Common_SelectedSize"] = "Selected Size",
                ["Common_SelectedSizeLabel"] = "Selected Size: ",
                ["Common_Publisher"] = "Publisher: {0}",
                ["Common_SourceInfo"] = "Source: {0}",
                ["Common_Risk"] = "Risk: {0}",
                ["Common_Grade"] = "Grade: {0}",
                ["Common_Success"] = "Success",
                ["Common_Failed"] = "Failed",
                ["Common_Warning"] = "Warning",
                ["Common_Error"] = "Error",
                ["Common_Refresh"] = "Refresh",
                ["Common_Close"] = "Close",
                ["Games_DeleteProfile"] = "Delete game profile",
                ["Common_Apply"] = "Apply",
                ["Common_Restore"] = "Restore",
                ["Common_Save"] = "Save",
                ["Common_Cancel"] = "Cancel",
                ["Common_Retry"] = "Retry",
                ["Common_Loading"] = "Loading...",
                ["Common_Scanning"] = "Scanning...",
                ["Common_Cleaning"] = "Cleaning...",
                ["Common_NoData"] = "No data available.",
                ["Common_NoResults"] = "No results found.",

                // Drawer
                ["Drawer_RoleTitle"] = "💡 What does it do?",
                ["Drawer_ImpactTitle"] = "⚠️ What happens if disabled/removed?",
                ["Drawer_RecTitle"] = "🎯 Can I disable or remove it?",
                ["Drawer_Close"] = "Close Details",

                // Recovery Banner
                ["Recovery_Banner_Title"] = "⚠️ Unclean Optimization Session Detected",
                ["Recovery_Banner_Desc"] = "A previous game session ended abnormally. Click [Restore Baseline] to revert system settings safely.",
                ["Recovery_Btn_Restore"] = "Restore Baseline Now 🔄",
                ["Err_SafeguardNotice"] = "Safeguard Guarantee: Baseline snapshot safely preserved.",
                ["Btn_Dismiss"] = "Dismiss",

                // Priorities
                ["Priority_High"] = "High",
                ["Priority_AboveNormal"] = "Above Normal",
                ["Priority_Normal"] = "Normal",
                ["Priority_Low"] = "Low",
                ["Priority_RealTime"] = "RealTime",

                // Power Plans
                ["PowerPlan_High"] = "High Performance",
                ["PowerPlan_Balanced"] = "Balanced",
                ["PowerPlan_PowerSaver"] = "Power Saver",
                ["PowerPlan_Ultimate"] = "Ultimate Performance",

                // Profiles
                ["Profile_Gaming"] = "Gaming",
                ["Profile_Competitive"] = "Competitive",
                ["Profile_Safe"] = "Safe",
                ["Profile_Balanced"] = "Balanced",
                ["Profile_Aggressive"] = "Aggressive",
                ["Profile_Experimental"] = "Experimental",
                ["Profile_Safe_Desc"] = "Applies only 'Safe' items. Changes the system the least.",
                ["Profile_Balanced_Desc"] = "Applies 'Safe' and 'Advanced' items. 'Experimental' items are excluded.",
                ["Profile_Gaming_Desc"] = "Applies every item that is turned on, including 'Experimental' ones.",
                ["Profile_Aggressive_Desc"] = "Applies every item that is turned on, including 'Experimental' ones.",
                ["Profile_Experimental_Desc"] = "Applies every item that is turned on, including 'Experimental' ones.",

                // Games View
                ["Games_Title"] = "My Games Catalog",
                ["Games_ScanBtn"] = "🔍 Auto Scan Games",
                ["Games_CancelScanBtn"] = "Cancel Scan",
                ["Games_AddGame"] = "➕ Add Game",
                ["Games_Filter_All"] = "All",
                ["Games_Filter_Auto"] = "Discovered",
                ["Games_Filter_Manual"] = "Custom",
                ["Games_Filter_Missing"] = "Missing EXE",
                ["Games_AutoBoost"] = "Auto Boost",
                ["Games_AutoBoost_Toggle"] = "Auto Boost",
                ["Games_Profile_Label"] = "Profile",
                ["Games_Priority_Label"] = "Priority",
                ["Games_Path_Label"] = "Path",
                ["Games_Launcher_Label"] = "Launcher",
                ["Games_Search_Placeholder"] = "Search games...",
                ["Games_Empty_Title"] = "No games registered.",
                ["Games_Empty_Desc"] = "Click [Auto Scan Games] to discover games installed on your PC.",

                // Boost View
                ["Boost_Title"] = "Manual Boost & Engine Control",
                ["Boost_HeaderTitle"] = "Game Boost",
                ["Boost_HeaderSubtitle"] = "Choose what a boost changes, and check the current state and the last result. Restore returns to the state before the boost.",
                ["Boost_SelectGame"] = "Select Target Game",
                ["Boost_ProfileSelect"] = "Select Optimization Profile",
                ["Boost_ApplyBtn"] = "⚡ Apply Boost Now",
                ["Boost_ExecuteBtn"] = "⚡ Execute Boost",
                ["Boost_RestoreBtn"] = "🔄 Restore Baseline",
                ["Boost_Results_Title"] = "Applied Optimization Details",
                ["Boost_ResultsTitle"] = "Applied Optimization Details",
                ["Boost_Status_Title"] = "Current Status",
                ["Boost_State_Label"] = "Status: ",
                ["Boost_Target_Label"] = "Target: ",
                ["Boost_Target_System"] = "Whole system (no game running)",
                ["Boost_Target_SystemShort"] = "Whole system",
                ["Boost_Profile_Title"] = "Boost Profile",
                ["Boost_Profile_Sub"] = "Used for a manual boost when no game is running. Each game's own profile can be changed in the game list.",
                ["Boost_Profile_ActiveGameNote"] = "The running game '{0}' uses its own profile ({1}) right now.",
                ["Boost_Plan_Title"] = "What a boost applies",
                ["Boost_Plan_Summary"] = "{0} applied · {1} skipped",
                ["Boost_Plan_RefreshValues"] = "Check current values",
                ["Boost_Plan_CurrentLabel"] = "Current: ",
                ["Boost_Plan_State_Apply"] = "Will apply",
                ["Boost_Plan_State_Disabled"] = "Off",
                ["Boost_Plan_State_Profile"] = "Excluded by profile",
                ["Boost_Plan_NotLoaded"] = "Preparing the optimization engine...",
                ["Boost_Plan_PriorityPerGame"] = "Applied to the game process when a game runs",
                ["Boost_Plan_ValueUnknown"] = "Unavailable",
                ["Boost_LastTitle"] = "Last Boost Result",
                ["Boost_LastSummary"] = "{0:yyyy-MM-dd HH:mm} · {1} · {2} profile · {3} applied · {4} skipped · {5} failed",
                ["Boost_Empty"] = "No boost has run yet. Press 'Execute Boost' or start a game with auto-boost on, and the result appears here.",
                ["Risk_Safe"] = "Safe",
                ["Risk_Advanced"] = "Advanced",
                ["Risk_Experimental"] = "Experimental",
                ["Settings_PowerPlan_Title"] = "Power Plan Switch",
                ["Settings_PowerPlan_Desc"] = "Switches to the High Performance plan during a boost and back to the original plan on restore.",
                ["Games_ProfileLabel"] = "Profile: ",
                ["Games_ProfileCycle"] = "Change game boost profile (Safe → Balanced → Gaming)",

                // Optimizers View & Names
                ["Opt_Title"] = "Advanced Optimization Engine",
                ["Opt_Subtitle"] = "Manage kernel, network, timer resolution, and low-level system settings.",
                ["Opt_Safe_Category"] = "Safe Optimizations (SAFE)",
                ["Opt_Advanced_Category"] = "Advanced Optimizations (ADVANCED)",
                ["Opt_Experimental_Category"] = "Experimental Tuning (EXPERIMENTAL)",
                ["Opt_Btn_Apply"] = "Apply",
                ["Opt_Btn_Restore"] = "Restore",
                ["Opt_Status_Success"] = "Applied",
                ["Opt_Status_Restored"] = "Restored",
                ["Opt_Status_Failed"] = "Failed",
                ["Opt_Status_Skipped"] = "Skipped",
                ["Opt_RebootRequired"] = "Reboot Required",

                ["Opt_CoreParking"] = "CPU Core Parking",
                ["Opt_CoreParking_Desc"] = "Prevents cores from entering sleep mode to reduce latency.",
                ["Opt_HAGS"] = "Hardware-Accelerated GPU Scheduling (HAGS)",
                ["Opt_HAGS_Desc"] = "Allows GPU to manage its memory to improve responsiveness.",
                ["Opt_TimerResolution"] = "Timer Resolution Optimization (0.5ms)",
                ["Opt_TimerResolution_Desc"] = "Maximizes Windows timer resolution to reduce micro-stuttering.",
                ["Opt_HPET"] = "High Precision Event Timer (HPET) Audit",
                ["Opt_HPET_Desc"] = "Audits HPET to prevent overhead and frame drops.",
                ["Opt_BCD"] = "Boot Configuration Data (BCD) Audit",
                ["Opt_BCD_Desc"] = "Audits dynamic tick state to verify system stability.",
                ["Opt_Registry"] = "Network & System Registry",
                ["Opt_Registry_Desc"] = "Disables Nagle's algorithm and enhances system responsiveness.",
                ["Opt_GameMode"] = "Windows Game Mode / DVR",
                ["Opt_GameMode_Desc"] = "Disables background recording (DVR) and enables Windows Game Mode.",
                ["Opt_PowerPlan"] = "Power Plan Optimizer",
                ["Opt_PowerPlan_Desc"] = "Switches Windows to High Performance power plan during gaming sessions.",
                ["Opt_ProcessPriority"] = "Game Process Priority",
                ["Opt_ProcessPriority_Desc"] = "Elevates game process scheduling priority to High.",
                ["Opt_Timer"] = "High Precision Timer Resolution",
                ["Opt_Timer_Desc"] = "Requests high-precision 0.5ms Windows kernel timer resolution for competitive frametimes.",

                // Cleaner View
                ["Cleaner_Title"] = "Safe Storage Cleaner",
                ["Cleaner_HeaderSub"] = "Safely cleans temporary files, shader cache, and browser junk.",
                ["Cleaner_SafeGuarantee_Banner"] = "Safety Guarantee: Personal files, save games, and registry keys are never touched.",
                ["Cleaner_StorageToClean"] = "Storage to Clean",
                ["Cleaner_CategoryBreakdown"] = "Category Breakdown",
                ["Cleaner_Btn_Scan"] = "🔍 Analyze Storage",
                ["Cleaner_Btn_Clean"] = "🧹 Clean Safe Items",
                ["Cleaner_Scanning"] = "Scanning storage...",
                ["Cleaner_Cleaning"] = "Cleaning files...",
                ["Cleaner_Ready"] = "Scan complete. Review items to clean.",
                ["Cleaner_NothingToClean"] = "No temporary files found. System is clean!",
                ["Cleaner_CleanComplete"] = "Cleanup complete! Freed {0:N0} MB disk space.",
                ["Cleaner_Item_UserTemp"] = "User Temporary Files",
                ["Cleaner_Item_WinTemp"] = "Windows Temporary Files",
                ["Cleaner_Item_Shader"] = "Shader Cache",
                ["Cleaner_Item_Recycle"] = "Recycle Bin",

                // Debloat (App Management) View
                ["Debloat_Title"] = "App Management",
                ["Debloat_Subtitle"] = "Review and safely manage built-in and optional Windows packages.",
                ["Debloat_ScanBtn"] = "Search Apps",
                ["Debloat_RemoveBtn"] = "Remove",
                ["Debloat_Safe_Tab"] = "Safe to Remove",
                ["Debloat_Caution_Tab"] = "Caution Required",
                ["Debloat_Status_Ready"] = "Scan complete",
                ["Debloat_Status_Removed"] = "Removed",
                ["Debloat_SearchPlaceholder"] = "Search app name or publisher...",
                ["Debloat_SearchResults"] = "{0} results",
                ["Debloat_NoResults"] = "No results found.",
                ["Debloat_Filter_All"] = "All",
                ["Debloat_Filter_Keep"] = "Keep Recommended",
                ["Debloat_Filter_Optional"] = "Optional",
                ["Debloat_Filter_Removal"] = "Consider Removal",
                ["Debloat_Filter_Review"] = "Needs Review",
                ["Debloat_Filter_Protected"] = "Protected",
                ["Debloat_AppInfo"] = "App Information",
                ["Debloat_Status_Unknown_Detail"] = "Not enough information to verify. Removal is not recommended.",

                // Services View
                ["Services_Title"] = "Windows Background Services",
                ["Services_Subtitle"] = "Review active services and safely manage them only when needed.",
                ["Services_ScanBtn"] = "🔍 Analyze Services",
                ["Services_SearchPlaceholder"] = "Search service name or description...",
                ["Services_Filter_Running"] = "Running",
                ["Services_Filter_Stopped"] = "Stopped",
                ["Services_Filter_Optimizable"] = "Optimizable",
                ["Services_Btn_Disable"] = "Disable Service",
                ["Services_Btn_Restore"] = "Restore Default",
                ["Services_Btn_Stop"] = "Stop",
                ["Services_Btn_Start"] = "Start",
                ["Services_Category_Telemetry"] = "Telemetry & Diagnostics",
                ["Services_Category_Gaming"] = "Non-essential Gaming Services",

                // Startup View
                ["Startup_Title"] = "Windows Startup Applications",
                ["Startup_Subtitle"] = "Manage apps that start with Windows to reduce boot time and memory usage.",
                ["Startup_ScanBtn"] = "🔍 Scan Startup Apps",
                ["Startup_SearchPlaceholder"] = "Search startup app or path...",
                ["Startup_Filter_Enabled"] = "Enabled",
                ["Startup_Filter_Disabled"] = "Disabled",
                ["Startup_Btn_Refresh"] = "Refresh",
                ["Startup_Btn_Toggle"] = "Toggle Status",

                // Security View
                ["Security_Title"] = "Security Modules & Grid Scanner",
                ["Security_Subtitle"] = "Inspect grid software, third-party hooks, and security components on your system.",
                ["Security_ScanBtn"] = "🔍 Scan Security Items",
                ["Security_VerifyBtn"] = "Verify Integrity",
                ["Security_Btn_Scan"] = "Start Scan",
                ["Security_Btn_Uninstall"] = "Launch Uninstaller",
                ["Security_UninstallBtn"] = "Launch Uninstaller",

                // Snapshots View
                ["Snapshots_Title"] = "System Snapshots & Rollback Timeline",
                ["Snapshots_Subtitle"] = "View system state baseline points created before game optimizations and revert anytime.",
                ["Snapshots_Btn_Restore"] = "Restore Point",
                ["Snapshots_RestoreBtn"] = "Restore Selected",
                ["Snapshots_Btn_RestoreAll"] = "Restore All",
                ["Snapshots_RestoreAllBtn"] = "Restore All",
                ["Snapshots_Empty_Title"] = "No snapshots available.",
                ["Snapshots_Empty_Desc"] = "Snapshots are automatically created when game optimizations are applied.",

                // Logs View
                ["Logs_Title"] = "System Audit Logs",
                ["Logs_Subtitle"] = "Transparently records every system adjustment and optimization performed by Veloce.",
                ["Logs_Btn_Refresh"] = "Refresh",
                ["Logs_ClearBtn"] = "Clear Logs",
                ["Logs_Btn_Clear"] = "Clear Logs",
                ["Logs_ExportBtn"] = "Export",
                ["Logs_Btn_Export"] = "Export",

                // Settings View
                ["Settings_Title"] = "Settings",
                ["Settings_Subtitle"] = "Configure auto-start, boost triggers, display language, and backup policies.",
                ["Settings_General"] = "General",
                ["Settings_AutoStart"] = "Start with Windows",
                ["Settings_StartMinimized"] = "Start Minimized to System Tray",
                ["Settings_Gaming"] = "Gaming & Automation",
                ["Settings_Section_Gaming"] = "Gaming & Automation",
                ["Settings_Section_Optimizers"] = "Optimizer Engine Options",
                ["Settings_Section_Language"] = "Language & Interface",
                ["Settings_AutoBoost"] = "Auto Boost on Game Launch",
                ["Settings_AutoBoost_Desc"] = "Automatically apply the optimization profile when a registered game launches.",
                ["Settings_AutoRestore"] = "Auto Restore on Game Exit",
                ["Settings_AutoRestore_Desc"] = "Automatically rollback system settings to the baseline when the game exits.",
                ["Settings_Notifications"] = "Enable System Notifications",
                ["Settings_Notifications_Desc"] = "Show notification pills during boost and restoration.",
                ["Settings_LanguageTheme"] = "Language & Appearance",
                ["Settings_Language"] = "Display Language",
                ["Settings_LanguageChoice"] = "Select Display Language",
                ["Settings_LanguageChoice_Sub"] = "Select default interface language (Korean / English).",
                ["Settings_Lang_KR"] = "Korean",
                ["Settings_Lang_EN"] = "English (Default)",
                ["Settings_Theme_Title"] = "App Theme",
                ["Settings_Theme_Sub"] = "Select Dark, Light, or System theme.",
                ["Settings_AdvOpt_Title"] = "Advanced Optimization Engine",
                ["Settings_AdvOpt_Sub"] = "Enable system core-level performance tuning.",
                ["Settings_CoreParking_Title"] = "CPU Core Parking Optimization",
                ["Settings_CoreParking_Desc"] = "Keeps all CPU cores active during gaming sessions.",
                ["Settings_Timer_Title"] = "Timer Resolution Optimization (0.5ms)",
                ["Settings_Timer_Desc"] = "Minimizes kernel scheduler timer resolution to reduce jitter.",
                ["Settings_Priority_Title"] = "Process Priority Optimization",
                ["Settings_Priority_Desc"] = "Elevates running game process scheduling priority to High.",
                ["Settings_Btn_Save"] = "Save Preferences",
                ["Settings_SaveBtn"] = "Save Preferences",
                ["Settings_SavedNotice"] = "Settings saved successfully.",

                // Dialogs & Messages
                ["Dialog_Error_Title"] = "Error",
                ["Dialog_Success_Title"] = "Complete",
                ["Dialog_Confirm_Title"] = "Confirm",
                ["Dialog_Confirm_Text"] = "Are you sure you want to proceed?",
                ["Dialog_NoSelection_Title"] = "No Items Selected",
                ["Dialog_NoSelection_Text"] = "Please select at least one item to clean.",
                ["Dialog_OpSuccess_Text"] = "Operation completed successfully.",
                ["Dialog_OpFailed_Text"] = "An error occurred while executing the operation.",
                ["Dialog_AdminRequired_Text"] = "Administrator elevation is required.",
                ["Dialog_RebootRequired_Text"] = "A system reboot is required to apply changes.",

                // Backward-compatible Aliases
                ["Clean_ScanBtn"] = "🔍 Analyze Storage",
                ["Clean_CleanBtn"] = "🧹 Clean Safe Items",
                ["Clean_ProtectedTitle"] = "Protected Items",
                ["Debloat_KeepBadge"] = "Keep Recommended",
                ["Svc_ScanBtn"] = "🔍 Analyze Services",
                ["Svc_ProtectedBadge"] = "Windows Essential",
                ["Sec_ScanBtn"] = "🔍 Scan Security Items",
                ["Sec_UninstallBtn"] = "Launch Uninstaller",
                ["Startup_Toggle"] = "Toggle Status",
                ["Snap_RestoreBtn"] = "Restore Point",
                ["Snap_RestoreAllBtn"] = "Restore All",
                ["Logs_RefreshBtn"] = "Refresh",
                ["Set_Language"] = "Display Language",
                ["Set_AutoBoost"] = "Auto Boost",
                ["Set_AutoRestore"] = "Auto Restore",
                ["Set_SaveBtn"] = "Save Preferences",

                // Tray, banners, notifications & settings
                ["Settings_AutoStart_Desc"] = "Launches Veloce in the tray at sign-in so games are detected automatically.",
                ["Settings_StartMinimized_Desc"] = "Starts hidden in the system tray without opening the window.",
                ["Settings_CloseToTray"] = "Minimize to tray when closing",
                ["Settings_CloseToTray_Desc"] = "Keeps game detection running in the background. Use the tray menu to exit completely.",
                ["Settings_GameMode_Title"] = "Force Windows Game Mode",
                ["Settings_GameMode_Desc"] = "Turns on Windows Game Mode during boost and reverts it afterwards.",
                ["Settings_Registry_Title"] = "Multimedia Scheduler Responsiveness",
                ["Settings_Registry_Desc"] = "Lowers the background multimedia reservation to 0 so games get CPU time first.",
                ["Banner_Recovery_Title"] = "Previous session was not restored",
                ["Banner_Recovery_Desc"] = "Veloce exited unexpectedly; some system settings may still be in boost state.",
                ["Banner_Recovery_Btn"] = "Restore Now",
                ["Common_Working"] = "Working...",
                ["Tray_Open"] = "Open Veloce",
                ["Tray_Boost"] = "Boost Now",
                ["Tray_Restore"] = "Restore System",
                ["Tray_Exit"] = "Exit",
                ["Tray_RunningInBackground"] = "Veloce keeps running in the system tray.",
                ["Notify_BoostApplied"] = "Boost applied for {0} ({1} changes)",
                ["Notify_BoostFailed"] = "Boost failed for {0} - changes were rolled back.",
                ["Notify_Restored"] = "{0} exited - system settings restored.",
                ["Debloat_ResultCount"] = "{0} items",
                ["Debloat_Removing"] = "Removing: {0}",
                ["Games_ScanProgress"] = "Scanning {0}... ({1} found)",
                ["Games_ScanComplete"] = "Scan complete: {0} games verified",
                ["Games_ScanCancelled"] = "Scan cancelled.",
                ["Games_ScanError"] = "Scan error: {0}",
                ["Err_Boost_Title"] = "Boost Error",
                ["Err_Restore_Title"] = "Restore Error",
                ["Err_Service_Title"] = "Service Control Error",
                ["Err_Startup_Title"] = "Startup Item Error",
                ["Err_Debloat_Title"] = "App Removal Failed",
                ["Err_Debloat_Desc"] = "Could not remove package: {0}",
                ["Err_Restore_Partial"] = "Some items could not be restored. Check the audit log.",
                ["Drawer_Error_Desc"] = "Failed to load item details.",
                ["Drawer_PublisherLabel"] = "Publisher: ",
                ["Drawer_RiskLabel"] = "Risk: ",
                ["Drawer_GradeLabel"] = "Level: ",
                ["Drawer_SourceLabel"] = "Source: ",
                ["App_VersionLabel"] = "Gaming System Utility ",
                ["Games_Subtitle_Default"] = "Manage auto-discovered and manually added game profiles.",
                ["Logs_OpenFolderBtn"] = "Open Log Folder",
            }
        };

        public string GetString(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return string.Empty;

            if (_strings.TryGetValue(_currentLanguage, out var dict) && dict.TryGetValue(key, out var val))
            {
                return val;
            }

            if (_strings["ko-KR"].TryGetValue(key, out var fallbackVal))
            {
                return fallbackVal;
            }

            if (_strings["en-US"].TryGetValue(key, out var enFallbackVal))
            {
                return enFallbackVal;
            }

            // Log missing key safely without exposing raw [KEY] on the UI
            try
            {
                var logDir = AppPaths.LogsDirectory;
                Directory.CreateDirectory(logDir);
                File.AppendAllText(
                    Path.Combine(logDir, "localization.log"),
                    $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss UTC}] MissingKey: '{key}', Culture: '{_currentLanguage}'{Environment.NewLine}");
            }
            catch
            {
                // Ignore file write errors
            }

            return key;
        }

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
