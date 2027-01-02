# Veloce 프로젝트 인수인계 — 모든 AI용

최신 2.0 개발 브랜치는 `development/veloce-2.0`이며 .NET 10을 사용한다. 현재 범위와 Windows 검증 방법은 [2.0 개발 현황](VELOCE_2_DEVELOPMENT.md)을 참고한다. 아래 인수인계 내용은 기존 1.x 작업 기록이다.

이 문서는 2026-11-27 한국 시간 기준의 인수인계 기록이다. 작업을 시작할 때 현재 브랜치, `git status`, 최근 커밋, 관련 코드와 최신 CI·릴리즈를 다시 확인한다. 사용자에게 한국어로 설명하고, 사용자가 요청한 목표를 구현과 검증까지 진행한다.

## 프로젝트와 현재 상태

- 저장소: `GameHaff/veloce`, 기본 브랜치 `main`. 확인 당시 비공개 저장소다.
- Veloce는 Windows 게임 검색·감지와 시스템 최적화를 위한 WPF 데스크톱 앱이다. 한국어와 영어를 지원하고, 시스템 변경 전 스냅샷을 만들고 복원하는 것을 목표로 한다.
- 기술 스택: C#, .NET 8, WPF, Win32 및 Windows 시스템 API. 앱 대상은 `net8.0-windows`이고 개발 요구 사항은 Windows 10/11 x64와 .NET 8 SDK 8.0.400 이상이다.
- 확인한 앱 버전은 `1.0.9`다. 프로젝트 버전은 `Source/Veloce.App/Veloce.App.csproj`, 화면 버전 표시는 `Source/Veloce.App/ViewModels/MainViewModel.cs`에 있다. 버전 변경 시 서로 일치하는지 확인한다.
- `README.md`, `CHANGELOG.md`, `Docs/PROJECT_HISTORY.md`는 각각 오래된 버전, 테스트 수 또는 특정 PC 경로를 포함한다. 이 문서를 포함해 문서의 과거 기록보다 현재 소스와 실제 실행 결과를 우선한다.

## 최근 UI/UX 리디자인과 브랜치 현황

- 사용자는 대시보드 참고 이미지를 Veloce의 공식 디자인 기준으로 지정했다. 어두운 네이비 배경, 절제된 블루·바이올렛 강조, V자 심볼, 읽기 쉬운 수치와 Windows 데스크톱 사용성을 선호한다. 참조 이미지는 이전 대화에 첨부되어 있다. 다른 세션에서 이미지 원본이 필요하면 사용자에게 요청한다.
- 확인 당시 `main`은 `0c1342e`이며, UI 변경은 `ui/veloce-blue-violet`의 `f60ad3f`에 있다. 이 브랜치는 원격에 푸시되어 있으나 `main`에 병합되지 않았고 확인 시 열린 PR이 없었다. 이후 작업 전 원격 상태를 재확인한다. 기존 릴리즈 v1.0.9에는 새 UI가 포함되지 않는다.
- `6c5773b`: WPF 전체 화면의 팔레트와 공통 스타일을 변경하고 사이드바, 검색, 대시보드, 테마, 확인 창과 로고를 구현했다. `1132059`: 캡처에서 발견한 카드 대비와 안전 모드 표시를 수정했다. `f60ad3f`: 대시보드에 게임 감지 → 최적화 → 복원 흐름을 추가하고 게임·복원 상태 설명을 다듬었다.
- 주요 구현 위치는 `MainWindow.xaml(.cs)`의 내비게이션·Ctrl+K 검색·창 제어, `Themes/Colors.Dark.xaml`, `Colors.Light.xaml`, `Theme.xaml`, `Views/DashboardView.xaml(.cs)`, `ViewModels/DashboardSession.cs`와 `MainViewModel.cs`다. `Assets/Veloce.svg`와 `Assets/Veloce.ico`, `Controls/BrandMark.xaml`, `UsageRing.cs`, `ConfirmButton.cs`가 새 자산과 공통 컨트롤이다. 게임 아이콘은 `Converters/GameArtworkConverter.cs`가 실행 파일에서 추출한다.
- 12개 기존 화면에 공통 색상·스타일을 적용하고 기존 명령 연결을 보존했다. 부스트·복원·정리 등 주요 수동 작업에는 확인 창을 연결했다. 기존 목록·설정 화면의 구조는 상당 부분 유지되어 있으므로, 전체 화면의 세부 UI 완성도까지 모두 확인됐다고 가정하지 않는다.
- 대시보드 게임 목록은 실제 프로필과 마지막 실행 기록을 사용하고 실행 중·등록됨·최근 실행을 구분한다. 복원 항목 수는 저장되고 활성 상태이며 복원되지 않은 스냅샷의 `IsMutated && IsRestorable` 항목 기준이다. 이는 각 항목이 현재 시스템에서 반드시 복원에 성공한다는 보장은 아니다. 기록상 가능한 대상과 실제 복원 결과를 구분한다.
- 상단 흐름은 `DashboardSession.Describe`가 감지·최적화·복원 상태를 표시한다. 실제 값은 `MainViewModel`과 스냅샷에서 제공한다. 최근 실행한 게임 종료 시 자동 복원 안내는 감지·자동 복원 설정과 해당 게임의 복원 대상 기록을 기준으로 표시한다. 실제 변경 및 복구 결과를 표현할 때 기존 백엔드의 성공·실패 처리와 동기화 여부를 검토한다.
- CPU 클럭은 앱 시작 시 WMI에서 읽은 값이다. GPU 카운터를 사용할 수 없으면 대시보드 수치를 표시하지 않도록 했다. 사용량, 게임, 활동, 복원 상태에 가짜 데이터를 넣지 않는다.
- 가장 최근 Windows 검증은 [실행 45871864405](https://github.com/GameHaff/veloce/actions/runs/45871864405), 커밋 `f60ad3f`다. 빌드와 안전 모드 앱 시작 검증 성공, 108개 중 94개 통과·14개 건너뜀·실패 0개. 실제 시스템을 변경하는 일부 테스트는 건너뛰었다. 일반 대기·적용 상태의 히어로 이미지는 `Tests/Veloce.Tests/DashboardSessionTests.cs`가 테스트 상태로 렌더링한 것이고, 실제 시스템 최적화를 수행한 검증은 아니다. 아티팩트 `windows-test-results/dashboard-states`와 `windows-gui-results`는 보관 기간이 14일이라 만료될 수 있다.
- 아직 필요한 확인: 실제 Windows에서 일반 모드 게임 감지→최적화→종료→복원의 결과와 오류 처리, 여러 화면의 키보드·포커스·작은 창·DPI·한국어/영어·다크/라이트 테마, 검색과 확인 창의 상호작용을 검증한다. 위 CI 성공을 모든 수동 동작과 모든 해상도의 검증으로 표현하지 않는다.

## 코드 위치

- `Source/Veloce.App`: WPF 진입점, `MainWindow`, `Views`, `ViewModels`, `Themes`, 변환기 및 백그라운드 초기화. `App.xaml.cs`는 `--safe-mode`를 처리하고 `%LOCALAPPDATA%\Veloce\Logs`에 시작·오류 로그를 기록한다.
- `Source/Veloce.Core`: 상태 머신, 스냅샷, 복구, 설정, 로깅, 모델, 한국어·영어 문자열 및 단일 인스턴스 처리.
- `Source/Veloce.Native`: Windows 네이티브 연동. `Source/Veloce.Hardware`: 하드웨어 상태 수집.
- `Source/Veloce.GameDetection`: 게임 프로필, 실행 감지와 Steam, Epic, Riot, Nexon, Blizzard, EA 검색.
- `Source/Veloce.Optimization`: 부스트 및 개별 최적화기. `Source/Veloce.Cleaner`: 정리 모듈. `Source/Veloce.Management`: 서비스·보안·시작 항목 관리.
- `Tests/Veloce.Tests`: xUnit 테스트. `WpfTestHost.cs`는 테스트 동안 살아 있는 STA 디스패처를 제공한다. 화면 테스트에서 이 디스패처를 종료하거나 시간 초과를 성공으로 처리하지 않는다.
- `Scripts/Test-WindowsGui.ps1`: 앱을 안전 모드로 시작하고 메인 창, 응답, UI 요소, 시작·오류 로그를 확인하며 스크린샷을 저장한다.

## 개발과 검증

Windows PowerShell에서 저장소 루트 기준:

```powershell
dotnet restore Veloce.sln
dotnet build Veloce.sln -c Release --no-restore
dotnet test Tests/Veloce.Tests/Veloce.Tests.csproj -c Release --no-build --no-restore
dotnet run --project Source/Veloce.App/Veloce.App.csproj -- --safe-mode
```

Linux에서는 `.NET 8` SDK로 `dotnet build Veloce.sln -c Release -p:EnableWindowsTargeting=true` 교차 빌드가 가능하지만, WPF 앱과 기존 WPF 테스트 실행에는 Windows Desktop 런타임이 필요하다. 실제 UI·테스트 검증은 Windows에서 수행한다.

`.github/workflows/windows-ci.yml`은 `main` 푸시, PR 및 수동 실행에서 Windows 빌드·GUI 스모크 테스트·테스트를 수행한다. `main` 실행에서는 .NET 런타임 포함 `win-x64` 단일 실행 파일도 만들고, 그 실행 파일을 안전 모드로 검증한다. 결과는 `windows-gui-results`, `windows-test-results` 아티팩트에 저장되며 성공한 `main` 빌드는 `veloce-portable-win-x64`도 보관한다. GUI 검증은 시작·응답 확인이며 모든 버튼이나 실제 시스템 최적화의 검증은 아니다. CI 화면 해상도로 인해 스크린샷에서 창 일부가 잘릴 수 있다.

릴리즈 당시 실행 `44927828824`는 106개 중 92개 통과, 14개 건너뜀, 실패 0개였다. UI 브랜치의 최신 확인 결과는 위 리디자인 항목을 참조한다. 실제 시스템을 변경하는 일부 통합 테스트는 코드에서 명시적으로 건너뛴다. 최신 결과는 GitHub Actions에서 다시 확인한다. 성공한 `main` 실행 `44928119874`도 있다. 실패한 실행이 있으면 로그와 TRX, GUI 결과를 확인하고, 실패·건너뜀·중단을 구분해 보고한다.

## 제품 변경 시 주의할 점

- 안전, 가역성, 안정성을 우선한다. 시스템 설정 변경에는 기존 스냅샷, 실제 적용 결과 확인, 실패 시 롤백과 복구 경로를 살펴본다. 이 원칙은 설계 목표이며 모든 환경에서 완전한 복원이 입증됐다는 뜻은 아니다.
- 개인 문서, 다운로드, 사진, 게임 저장 파일을 삭제하거나 최적화 대상으로 삼지 않는다. 정리 경로와 실행 전 선택·결과를 검증한다.
- 관리자 권한, 레지스트리, 서비스, 전원 계획, 프로세스 우선순위 등의 동작은 Windows 버전과 권한에 의존한다. 실제 시스템 변경 테스트를 수행할 때는 테스트 대상과 영향 범위를 먼저 확인한다.
- 사용자에게 보이는 변경은 한국어·영어와 다크·라이트 테마를 함께 확인한다. 읽기 전용 속성에 대한 WPF `Run.Text` 바인딩은 `Mode=OneWay`가 필요하다. 대시보드의 세 속성에서 이 오류로 시작 시 예외가 발생했던 이력이 있다.
- `Scripts/git-watch-sync.ps1` 등 자동 동기화 스크립트는 변경을 자동 커밋·푸시할 수 있으므로 사용자가 명시적으로 원할 때만 실행한다. 사용자 변경 사항을 보존하고, 무단 초기화나 강제 푸시를 하지 않는다.

## 릴리즈

확인된 최신 릴리즈는 `v1.0.9`이며, 태그가 가리키는 빌드 커밋은 `6944716bc76a4c7d761bfd7390fe1c2a988962f1`이다. `f287280`은 릴리즈 업로드 워크플로 추가 커밋이고, 확인 당시 `main`은 인수인계 문서가 추가된 `0c1342e`이다. [릴리즈 페이지](https://github.com/GameHaff/veloce/releases/tag/v1.0.9)에는 .NET 8 런타임을 포함한 `Veloce-win-x64.exe`와 SHA-256 파일이 있다. 배포 파일은 Windows 안전 모드에서 시작 검증했고, 릴리즈에서 다시 다운로드해 체크섬을 확인했다.

Windows에서 재현할 포터블 빌드:

```powershell
dotnet publish Source/Veloce.App/Veloce.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o Build/Standalone
```

`.github/workflows/upload-release.yml`은 수동 실행으로 기존 릴리즈 초안에 성공한 `main` Windows CI 아티팩트를 업로드한다. 입력은 버전 태그와 CI 실행 ID이며, 초안의 대상 SHA와 성공한 CI의 SHA가 일치해야 한다. 업로드 후 실제 자산의 해시·파일 및 릴리즈 상태를 확인한다. 릴리즈 게시와 기존 자산 교체는 사용자의 요청 범위에 맞춰 수행한다.

## 작업 순서

1. 현재 저장소와 요청을 확인하고 관련 코드·기존 테스트를 읽는다. 확인되지 않은 이전 주장이나 진행률을 사실로 단정하지 않는다.
2. 요청 범위의 변경을 구현하고 관련 테스트를 실행한다. Windows 전용 기능은 Windows 머신이나 기존 Actions에서 확인한다.
3. UI 변경이면 실제 실행 화면과 오류 로그를 확인한다. 테스트는 통과·실패·건너뜀·미실행을 구분한다.
4. 결과, 사용한 검증, 남은 제한과 필요 시 파일·실행 링크를 한국어로 보고한다.

## Copilot 첫 시작 프롬프트

```text
이 저장소는 Windows 게임 검색 및 시스템 최적화 앱 Veloce야. 먼저 Docs/COPILOT_HANDOFF.md 전체를 읽고 현재 브랜치, 작업 트리, 최신 코드와 GitHub Actions 상태를 확인해줘. 최신 UI 작업은 ui/veloce-blue-violet 브랜치에 있으며 main과 구분해서 확인해줘. 문서의 과거 기록과 현재 코드가 다르면 현재 코드와 실행 결과를 기준으로 삼아줘.

앞으로 내가 요청하는 작업은 관련 코드와 기존 테스트를 확인하고 구현부터 검증까지 진행해줘. 안전과 복원 가능성을 우선하고, 실제 시스템 변경과 개인 데이터에 영향을 주는 동작은 특히 신중하게 다뤄줘. UI 변경은 한국어·영어와 테마를 고려하고 Windows에서 실행 화면을 확인해줘. 기존 Windows Actions를 활용해 테스트 결과와 스크린샷을 직접 확인하고 실패하면 원인을 조사해줘. 테스트의 통과, 실패, 건너뜀, 미실행을 구분해 한국어로 설명해줘. 내 작업 내용을 보존하고 자동 커밋·푸시 스크립트는 실행하지 마.

우선 현재 상태와 작업 준비 여부를 짧게 정리하고, 내가 할 일을 알려줄 때까지 기다려줘.
```
