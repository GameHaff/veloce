# Changelog

All notable changes to **Veloce** will be documented in this file.

## [2.0.0-rc.4] - 2027-01-02 (Veloce 2.0 출시 후보)

- **토글 스위치(`ToggleSwitch`) 슬라이드·트랙 복구**: `ControlTemplate.Triggers` 내부의 `TemplatedParent` 바인딩 27건을 `Self`로 수정하고, 동결된 `TransformGroup`을 가변 인스턴스로 교체하는 `Motion.ToggleSlide` 첨부 동작을 도입해 체크/해제 시 모니터 주사율(`60~144fps`)에 맞춰 노브 이동(`X: 0 ↔ 20`) 및 파란 트랙 페이드(`Opacity: 0 ↔ 1`)가 정상 동작하도록 수정했습니다.
- **애니메이션 프레임 저하 개선**: 사이드바 열기/닫기 `Width` 레이아웃 애니메이션을 `SidebarShell.Clip` + `TranslateTransform` 기반 GPU 합성 애니메이션으로 교체하고, `AnimatePageEntrance()`와 사이드바 전환에 `Motion.AttachTransientCache`를 적용했으며 나머지 XAML `Storyboard` 18개에 `Timeline.DesiredFrameRate="120"`을 지정했습니다.
- **프로필 편집 창·확인 다이얼로그 UI 통일**: `GameProfileEditorWindow` 및 `ConfirmButton`의 기본 파란 Win32 타이틀바를 `WindowStyle.None` + `WindowChrome` + Win11 둥근 모서리 헤더로 통일하고, 프로필 편집 창의 체크박스 3개를 `SurfaceBrush` 카드 행 + `ToggleSwitch` 스타일로 교체했습니다.

## [2.0.0-rc.3] - 2027-01-02 (Veloce 2.0 출시 후보)

- **관리자 권한 시작 전환 (`requireAdministrator`)**: `Veloce.exe`가 시작 시 항상 관리자 권한으로 실행되도록 매니페스트·인스톨러(`runascurrentuser`)·CI 검증을 동기화하고, `Veloce.PowerBroker` 화이트리스트·보호 서비스 차단·스냅샷 가역성·수동 동의 정책은 그대로 유지했습니다.
- **고주사율 전환 모션 및 토글 슬라이더 애니메이션**: 전역 60fps 기본값을 유지하면서 짧은 전환·토글·사이드바 애니메이션에만 디스플레이 주사율(`60~144fps`)을 적용하고, `ToggleSwitch`의 트랙 페이드 및 `TranslateTransform.X` 슬라이드 이동을 보강했습니다.
- **안전 정리(Cleaner) 자동 분석 및 잠긴 임시 파일 사전 필터**: 탭 진입 시 자동 읽기 전용 분석을 실행하고(중복 스캔 방지), 2단계 경량 사전 필터(추출 폴더·`.lock`·최근 1분 파일 사전 제외 후 `FileShare.None` 검사)와 건너뜀 파일 건수 배너 안내를 추가했습니다.
- **성능 측정(`성능 측정`) 명칭 변경 및 측정 시간 사용자 지정(`10~600초`)**: 메뉴/제목을 `성능 측정`으로 정비하고 빠른 프리셋(`30초/1분/3분/5분`) 및 직접 입력(`10~600초`), `CaptureConditions` 시간 일치 검증, 동적 최소 유효 구간 판정을 추가했습니다.
- **실시간 시스템 상태 갱신 속도 설정**: 대시보드 텔레메트리 갱신 주기를 설정에서 `0.5초~10초` 범위로 조절할 수 있도록 연결했습니다.
- **서브컬쳐 PC 게임 자동 검색 및 비게임 런처/유틸리티 자동 제외**: `HoYoPlayScanner`(붕괴: 스타레일, 원신, 젠레스 존 제로, 붕괴3rd)와 `SubcultureGameScanner`(명조, 니케, 소녀전선 2 등)를 추가하고, `Lossless Scaling` 등 유틸리티와 `NexonPlug`/`HYP`/`Minecraft Launcher` 등 런처를 자동 제외(기존 자동 등록분 정리 포함)했습니다.
- **런처·인게임 분리 및 로비 대기 복구 보류**: 리그 오브 레전드 등 런처 분리 게임에서 인게임 실행 시에만 최적화하고 매치 종료 후 런처 유지 동안 `로비 대기 중 (최적화 유지)` 상태(트레이 툴팁·대시보드 표시)와 무활동 자동 복원 타임아웃(`LobbyIdleRestoreMinutes`, 기본 `30분`)을 지원합니다.
- **대시보드·스냅샷·중복 부스트 안정성 개선**: 대시보드 상태 흐름을 2단계(`게임 실행 감지 중` / `최적화 중`)로 단순화하고, `BoostActive` 중 중복 부스트 시 `RecoveryRequired`로 오판하던 버그 수정 및 원인 안내 배너, `ActionButton` 정렬 바인딩 수정, `통합 변경 원장` → `전체 변경 기록` 번역을 개선했습니다.
- **접근성(UIA)·빈 화면/로딩 UX·대비·다국어·최소 창 줄바꿈 개선**: 누락된 사이드바 10개 및 대시보드 액션 4개 `AutomationId`/`Name` 보강, `ScheduledTasks`/`Debloat`/`Security`/`Boost` 빈·로딩 안내 카드 및 전역 `IsBusy` 진행 표시줄, `Services` 중지/시작 버튼 상태 제어, 라이트 테마 비활성 버튼 대비 상향, 대시보드 최근 활동 진단 로그 필터링, 한국어 모드 영어 혼입 제거, 최소 창(`760×500`) 줄바꿈 정리를 반영했습니다.

## [2.0.0-rc.2] - 2027-01-01 (Veloce 2.0 출시 후보)

- **업그레이드 레거시 `RUNASADMIN` 호환성 플래그 자동 정리 (#7)**: Inno Setup 설치/업그레이드 후 `HKCU`/`HKLM` `Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers`에 남아 있던 `{app}\Veloce.exe`의 `RUNASADMIN` 토큰만 안전하게 제거(다른 호환성 플래그 보존)해 `asInvoker` 및 CLI(`--status`) 실행을 복구했습니다. *(다중 사용자 환경에서 다른 Windows 계정의 `HKCU`에 구버전 플래그가 남아 있다면 해당 계정에서 레지스트리 값을 정리하거나 호환성 탭의 "관리자 권한으로 이 프로그램 실행" 체크를 해제하세요.)*
- **창 최대화 시 작업 표시줄 가림 수정 (#7)**: `MainWindow`에 `WM_GETMINMAXINFO` 훅을 추가해 모니터 작업 영역(`rcWork`, 자동 숨김 작업 표시줄 보정 포함)에 맞춰 좌측 하단 상태 카드가 잘리지 않도록 수정했습니다.
- **성능 화면 UX·가독성·접근성 보강 (#7)**: `전원 계획 변경 검토` 시 `계속`(`Performance.PowerPlanConfirm`) 버튼 자동 스크롤 노출, 측정 결과 카드의 어절 단위 `WrapPanel`(`TextWrapping="NoWrap"`) 배치로 `긴 프레임 0개` 줄바꿈 끊김 방지, `AccessibleBorder`로 `Performance.PermissionGuidance` UIA `Group` 피어 노출, `CaptureTarget`/`ExperimentPowerPlan` `ToString()` 오버라이드 및 `ItemContainerStyle` 추가.
- **OS 버전 감지 및 업데이트 확인 관찰성 개선 (#7)**: `WindowsVersionInfo.ReleaseLabel`이 레지스트리 `DisplayVersion`을 우선 반영하도록 수정(`26300` → `Windows 11 26H2`), 수동 업데이트 확인 시 확인 중 상태 문구(`Update_CheckingStatus`)·`[Updates]` 로그·`Settings.UpdateStatus` `AutomationId`를 추가했습니다.

## [2.0.0-rc.1] - 2026-12-30 (Veloce 2.0 출시 후보)

- **출시 후보(RC) 승격**: `v2.0.0-alpha.1`~`alpha.3`의 Windows CI 전체 통합 검증(단위 테스트 339건·통합 테스트 8종) 및 로컬 Windows 실기 QA(0~5단계 PASS) 완료를 바탕으로 정식 출시 후보(`v2.0.0-rc.1`)로 전환했습니다.
- **저장소 정식 통합 준비**: `origin/main`의 MIT `LICENSE`를 통합하고, PR #4의 대상 브랜치를 `main`(충돌 0건)으로 정리했습니다.
- **프리릴리즈 채널 표기 현행화**: 앱 부제·정보 화면 버전·프리릴리즈 업데이트 채널 라벨을 출시 후보(RC) 기준으로 정비했습니다.

## [2.0.0-alpha.3] - 2026-12-30 (개발 중인 Veloce 2.0)

- **테스트 데이터·로그 완전 격리 및 저장소 내구성 강화 (#5)**: `[ModuleInitializer]` 기반 `TestEnvironmentBootstrap`으로 단위 테스트 실행 시 `%LOCALAPPDATA%\Veloce`(설정·게임 목록·로그) 무오염 격리, 일시적 I/O 잠금 시 `games.json` 덮어쓰기 방지.
- **백그라운드 다중 PID 런처 중복 감지·저장 제거 (#5)**: 프로필 단위 단일 세션 + 다중 PID 승계 추적(`TrackedGame.Process` `volatile`·지연 해제)과 `RecordPlayed` 60초 최소 저장 간격, 보조 실행 파일 필터 정확 일치(`ngm`/`ngm64`)로 정상 게임 오탐 방지 및 반복 로그 노이즈 해소.
- **PresentMon ETW 권한 거부(`PM_EXIT=6`) 한/영 안내 UX 개선 (#6)**: 비관리자(`asInvoker`) 실행 시 `PresentMonPermissionException` 분류, 성능 탭 안내 배너 및 로케일 독립 SID(`S-1-5-32-559`) 기반 `Performance Log Users` 설정 명령 복사 버튼, DXGI/Vulkan 미수집 안내 보강.
- **Windows 검증 스크립트·가이드 현행화 (#5)**: 수동 동의 정책 2단계 실기 QA 절차 명시, `Test-WindowsFrameCapture.ps1 -Local` 미수행 사유 JSON 기록 및 Windows PowerShell 5.1 UTF-8 BOM 호환 보강.

## [2.0.0-alpha.2] - 2026-12-30 (개발 중인 Veloce 2.0)

- **알파/프리릴리즈 SemVer 업데이트 감지 및 설정 수동 확인 UI**: `GitHubReleaseUpdateChecker`에 SemVer 2.0 프리릴리즈 비교(`alpha.2 < alpha.10 < beta.1 < rc.1 < 2.0.0`)와 `/releases?per_page=15` 조회를 도입하고, 설정 정보 카드에 업데이트 채널 배지·**지금 업데이트 확인** 버튼·상태 피드백을 추가했습니다.
- **PresentMon 2.6.0 x64 인스톨러 선택 설치(기본 체크) 동봉 및 앱 자동 인식**: Windows x64 Inno Setup 인스톨러에 공식 `PresentMon-2.6.0-x64.exe`(SHA-256 검증)와 MIT `LICENSE.txt`·`THIRD_PARTY.txt`를 기본 체크 항목으로 동봉하고, `{app}\Tools` 경로 자동 인식 및 CI 설치/미설치/제거 자동 검증을 추가했습니다.
- **GitHub 소개(About/README) 전면 개편 및 PR #4 현행화**: 저장소 About 설명·토픽 및 `README.md`를 Veloce 2.0 알파 기준으로 개편했습니다.

## [2.0.0-alpha.1] - 2026-12-30 (개발 중인 Veloce 2.0)

- 시스템 설정 변경 전 원래 값을 저장하고, 외부 변경으로 인한 복원 충돌을 표시합니다.
- PresentMon 표시 프레임 측정, FPS 지표, 프레임타임 그래프와 JSON 내보내기를 추가했습니다.
- GPU 엔진 집계, 동시 게임 세션의 자동 복원, Windows 예약 작업 조회를 개선했습니다.
- 게임별 비교 기준 저장, 동기화된 커밋 메모리 표본, 제출 프레임 측정 경로를 추가했습니다.
- GOG, Roblox Player, Xbox·Microsoft Store 및 Ubisoft Connect의 설치 기록을 검색합니다.
- 동시 실행 게임의 프로세스 우선순위, 배터리 정책, 트레이 시작 및 숨긴 창의 하드웨어 수집을 개선했습니다.
- 예약 작업 실행 정보와 Windows 게임별 그래픽 설정 접근을 추가했습니다.
- 런타임을 .NET 10으로 전환했습니다.
- Inno Setup 기반 Windows 인스톨러를 추가했습니다. 업그레이드를 지원하고 제거 시 사용자 데이터 삭제 여부를 선택할 수 있으며, 설치·업그레이드·실행은 검증 스크립트와 CI 통합 검증으로 확인합니다.
- VALORANT 감지를 수정하고 게임 헬퍼 실행 파일을 검색 결과에서 제외했습니다.
- 창을 닫거나 최소화하면 시스템 트레이로 보내도록 했습니다.
- 대시보드 상태 애니메이션과 목록 필터링 공유, 캡처 피드백, 세션 상세 표시, 테마 가독성을 개선했습니다.
- **Obsidian Precision UI/UX 전면 리뉴얼 (Phase 1~4)**: 커스텀 `WindowChrome` 타이틀바·Win11 둥근 모서리, 확장/축소(232px↔60px) 사이드바, 12컬럼 Bento 대시보드 및 실시간 스파크라인, 2단 성능 측정 화면, 통합 Detail Drawer, Fluent 스타일 `SettingsCard`, 중앙 모달 `Ctrl+K` 커맨드 팔레트를 도입하고 다크/라이트 테마 토큰 대칭을 정비했습니다.
- **통일된 벡터 아이콘 시스템 및 새 브랜드 아이콘**: 앱·로컬라이제이션 문자열의 잔존 이모지를 제거하고 Lucide 스타일 24×24 벡터 아이콘(`Themes/Icons.xaml`)과 새 Obsidian Glass-Metal Squircle 앱 아이콘(`Veloce.ico`, `BrandMark.xaml`)으로 교체했습니다.
- **게임 성능 측정 편의성 개선**: PresentMon 2.6.0 x64 원클릭 자동 다운로드·SHA-256 검증·경로 영구 저장, 인게임 전역 단축키(`Ctrl+Shift+F10`), 게임 시작 시 자동 측정 및 시작 지연 프리셋(`30초/60초/120초`), 빠른 측정/고급 실험 2단 UI 분리를 추가했습니다.
- **진단성·확장성·업데이트 알림**: 스냅샷 격리·변경 원장·복원 지점·게임 검색 경로의 조용한 실패에 경고 로그를 추가하고, 프리셋 스키마 마이그레이션(`v1 → v2`)과 GitHub Releases 기반 조용한 앱 내 업데이트 알림(자동 설치 없음)을 구현했습니다.
- **Obsidian Precision 모션 애니메이션 UI**: 중앙 모션 엔진(`Motion.cs`), OS 애니메이션 설정 연동 + 설정 내 3단 토글(`시스템/켜기/끄기`), 사이드바·페이지·테마 전환 및 마이크로 인터랙션을 추가했습니다.
- **알파 버전 체계 전환 (`v2.0.0-alpha.1`) 및 배포 자동화**: 앱·인스톨러·CLI·로컬라이제이션 버전을 `v2.0.0-alpha.1`로 일괄 정비하고, 프리릴리즈→정식판 업데이트 비교 및 GitHub Actions 전체 11개 에셋 릴리즈 업로드를 지원합니다.

## [1.0.2] - 2026-08-19 (Game Discovery Engine)

### Added
- **Game Discovery Engine**:
  - Automatically discovers installed games across Steam, Epic Games, Riot Games, Nexon, Blizzard Battle.net, EA App, and custom folders.
  - Manifest parsing (`libraryfolders.vdf`, `appmanifest_*.acf`, Epic `.item` manifests).
  - Executable existence validation (`IsExecutableFound`) and `MISSING EXECUTABLE` status tracking.
  - Deduplication and merge engine preserving custom user settings.
  - Interactive UI with live scanning progress, launcher checkmarks, cancellation support, and category filtering (`전체`, `자동 검색됨`, `직접 추가`, `실행 파일 없음`).
- **4 New Automated Discovery Tests** (Total 26/26 Tests PASS).
