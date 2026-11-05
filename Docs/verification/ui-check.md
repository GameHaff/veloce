# Veloce 화면 점검 (자동화용 지시서)

이 문서는 AI 에이전트(Codex, Claude Code 등)가 Veloce 앱 화면을 **자동으로** 점검할 때 따르는 지시서다.
사람이 읽어도 그대로 수행할 수 있게 경로, 화면 요소 이름, 기대 결과를 모두 적었다.

## 0. 환경과 위치

| 항목 | 값 |
|---|---|
| 저장소 | `C:\dev\veloce` |
| 브랜치 | `claude/fervent-pascal-fbjdkg` |
| 실행 파일 | `C:\dev\veloce\Build\Standalone\Veloce.exe` (없으면 저장소 루트에서 `.\Scripts\Publish.ps1` 실행) |
| 사용자 데이터 | `%LOCALAPPDATA%\Veloce\` (`config.json`, `games.json`, `last_boost.json`, `Snapshots\`) |
| 로그 | `%LOCALAPPDATA%\Veloce\Logs\veloce_yyyyMMdd.log`, `%LOCALAPPDATA%\Veloce\Logs\crash.log` |
| 결과 저장 위치 | `C:\dev\veloce\Build\verify\ui-<yyyyMMdd_HHmmss>\` (`Build\`는 git이 무시한다) |
| 창 제목 | `Veloce - Gaming System Utility` |
| 프로세스 이름 | `Veloce` |

- 앱은 관리자 권한이 필요하다(`requireAdministrator`). **관리자 권한 PowerShell**에서 작업한다.
- 화면 조작은 Windows UI Automation으로 한다. Windows PowerShell 5.1이면
  `Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes` 후
  `[System.Windows.Automation.AutomationElement]`를 쓴다.
- 앱은 한 번에 하나만 실행된다. 이미 떠 있는데 exe를 다시 실행하면 기존 창이 앞으로 나온다.

## 1. 절대 하지 말 것

- 다음 버튼은 **누르지 않는다**. 시스템을 실제로 바꾼다.
  - 부스트: `⚡ 부스트 실행` / `⚡ Execute Boost`, `🔄 베이스라인 복원` / `🔄 Restore Baseline`
  - 대시보드 빠른 작업 카드(부스트 시작, 안전 정리, 시스템 복원), 상단의 `부스트 시작` 버튼
  - 기본 앱 관리: `제거` / `Remove`
  - 윈도우 서비스: `중지` / `Stop`, `시작` / `Start`
  - 시작 프로그램: 각 행의 활성화/비활성화 토글 버튼
  - 보안 및 그리드: `제거 프로그램 실행` / `Launch Uninstaller`
  - 안전 정리: `🧹 선택 항목 안전 정리` / `🧹 Clean Safe Items`
  - 스냅샷 화면의 복원 버튼, 고급 최적화 화면의 `적용` / `복원` 버튼
- `%LOCALAPPDATA%\Veloce`의 파일을 지우거나 옮기거나 직접 고치지 않는다. 설정은 **앱 화면에서만** 되돌린다.
- Veloce 프로세스를 강제로 끄지 않는다(`Stop-Process` 금지). 끌 때는 트레이 메뉴 `종료` / `Exit`를 쓴다.
- 화면 캡처는 **Veloce 창 영역만** 찍는다. 다른 앱 창이 찍히면 바로 지운다.
- 코드를 고치거나 커밋하지 않는다. 문제는 보고서에만 적는다.

## 2. 준비

1. 관리자 권한인지 확인한다. 아니면 멈추고 알린다.
2. 결과 폴더를 만든다.
3. 시작 전 상태를 결과 폴더에 저장한다.
   - `powercfg /getactivescheme`, `powercfg /list`, `powercfg /query` 출력
   - `%LOCALAPPDATA%\Veloce\config.json` 복사본(`config.before.json`). 점검 후 설정이 원래대로인지 비교하는 기준이다.
4. Veloce가 실행 중이 아니면 `Build\Standalone\Veloce.exe`를 실행하고, 창(`Veloce - Gaming System Utility`)이 뜰 때까지 최대 30초 기다린다.
5. 현재 언어를 확인한다(`config.before.json`의 `Language`). 아래 기대 문구는 한국어 기준이고, 영어 문구는 괄호 안에 적었다.

## 3. 사이드바 이동 방법

사이드바 버튼은 언어와 상관없는 AutomationId가 있다. 해당 요소를 찾아 `SelectionItemPattern.Select()`를 호출한다.

| 화면 | AutomationId |
|---|---|
| 대시보드 | `Nav_Dashboard` |
| 부스트 제어 | `Nav_Boost` |
| 게임 목록 | `Nav_Games` |
| 고급 최적화 | `Nav_Optimizer` |
| 안전 정리 | `Nav_Cleaner` |
| 기본 앱 관리 | `Nav_Debloat` |
| 윈도우 서비스 | `Nav_Services` |
| 보안 및 그리드 | `Nav_Security` |
| 시작 프로그램 | `Nav_Startup` |
| 스냅샷 & 복원 | `Nav_Snapshots` |
| 감사 로그 | `Nav_Logs` |
| 환경 설정 | `Nav_Settings` |

화면 안의 글자는 Text 요소의 `Name`으로 읽힌다. 각 화면에서 창 아래 모든 Text 요소의 `Name`을 모아 두면 기대 문구를 찾기 쉽다.
버튼, CheckBox, RadioButton은 `Name`(화면 낭독기용 이름)으로 찾는다.

## 4. 점검 항목

각 항목마다 결과를 `통과` / `실패` / `미확인`(이유 포함)으로 기록하고, 근거(읽은 문구, 개수)를 남긴다.

### A. 부스트 화면 (`Nav_Boost`)

A1. 다음 제목이 모두 보인다.
- `게임 부스트` (`Game Boost`)
- `현재 상태` (`Current Status`)
- `부스트 프로필` (`Boost Profile`)
- `부스트할 때 적용할 항목` (`What a boost applies`)
- `마지막 부스트 결과` (`Last Boost Result`)

A2. 항목 CheckBox 6개가 있고 이름이 다음과 같다.

| 한국어 | 영어 | 위험도 |
|---|---|---|
| `전원 계획 최적화` | `Power Plan Optimizer` | 안전 |
| `게임 프로세스 우선순위 최적화` | `Game Process Priority` | 안전 |
| `Windows 게임 모드 / DVR 최적화` | `Windows Game Mode / DVR` | 안전 |
| `네트워크 및 시스템 레지스트리 최적화` | `Network & System Registry` | 고급 |
| `CPU 코어 파킹 (Core Parking)` | `CPU Core Parking` | 고급 |
| `타이머 해상도 최적화 (0.5ms)` | `Timer Resolution Optimization (0.5ms)` | 실험적 |

- 각 CheckBox의 켜짐 상태(`TogglePattern.ToggleState`)를 기록한다. 이것이 시작 상태다.

A3. 화면을 연 뒤 10초 안에 `현재 값: ` (`Current: `)으로 시작하는 문구가 6개 나타난다. 내용을 기록한다.
`현재 값 확인` (`Check current values`) 버튼을 누르면 다시 채워진다. 이 버튼은 값을 읽기만 하므로 눌러도 된다.

A4. 요약 문구 `N개 적용 · M개 건너뜀` (`N applied · M skipped`)의 N과 M이, 항목 상태 문구 개수와 맞는다.
- 상태 문구: `적용 예정` (`Will apply`), `꺼짐` (`Off`), `이 프로필에서는 제외` (`Excluded by profile`)
- N = `적용 예정` 개수, M = 나머지 개수

A5. 프로필 RadioButton 3개: `안전 모드` (`Safe`), `균형` (`Balanced`), `게이밍` (`Gaming`). 지금 선택된 것을 기록한다.
`SelectionItemPattern.Select()`로 하나씩 선택하고, 2초 기다린 뒤 상태 문구를 센다. 기대 결과는 시작 상태에서 켜져 있던 항목 기준이다.
- `게이밍`: 켜진 항목은 모두 `적용 예정`
- `균형`: `타이머 해상도 최적화`만 `이 프로필에서는 제외`, 나머지 켜진 항목은 `적용 예정`
- `안전 모드`: 레지스트리, 코어 파킹, 타이머 해상도가 `이 프로필에서는 제외`, 나머지 켜진 항목은 `적용 예정`
- 각 경우 A4의 요약 숫자도 함께 맞는지 본다.
- 선택할 때마다 프로필 설명 문구가 바뀌는지 기록한다.
- 끝나면 **A5 시작 때 선택돼 있던 프로필로 되돌린다**.

A6. 스위치 연동
1. 부스트 화면에서 `Windows 게임 모드 / DVR 최적화` CheckBox를 끈다(`TogglePattern.Toggle()`). 그 항목이 `꺼짐`이 되고 요약 숫자가 바뀐다.
2. `Nav_Settings`로 이동한다. `Windows 게임 모드 활성화` (`Force Windows Game Mode`) CheckBox가 꺼져 있다.
3. 설정 화면에서 그 CheckBox를 다시 켠다.
4. `Nav_Boost`로 돌아오면 `Windows 게임 모드 / DVR 최적화`가 켜져 있고 `적용 예정`이다.
5. 설정 화면의 변경은 저장 버튼을 눌러야 파일에 남는다. `Nav_Settings`에서 `설정 저장` (`Save Preferences`) 버튼을 누른다.

A7. 설정 화면(`Nav_Settings`)에 `전원 계획 변경` (`Power Plan Switch`) CheckBox가 있다.

A8. `마지막 부스트 결과` 아래 두 경우 중 하나에 해당한다.
- 기록이 있는 경우: `날짜 · 대상 · 프로필 · 적용 N · 건너뜀 N · 실패 N` 형식의 줄과 항목별 결과 목록
- 기록이 없는 경우: `아직 부스트 기록이 없습니다.`로 시작하는 안내
- 어느 쪽인지 기록한다. `%LOCALAPPDATA%\Veloce\last_boost.json`이 있으면 기록이 있어야 한다.

A9. 캡처: 부스트 화면 전체(스크롤이 필요하면 위/아래 두 장), `균형` 선택 상태 한 장.

### B. 설명 채우기 (기본 앱 관리, 윈도우 서비스, 시작 프로그램)

목록이 비어 있으면 각 화면의 검색 버튼을 한 번 누른다. 이 버튼들은 읽기만 한다.
- `기본 앱 검색` (`Search Apps`)
- `🔍 서비스 상태 분석` (`🔍 Analyze Services`)
- `🔍 시작 프로그램 검색` (`🔍 Scan Startup Apps`)

각 화면에서 항목 설명(행의 두 번째 줄 문구)을 모두 모으고, 아래 **예전 기본 문구**가 몇 개인지 센다.

| 화면 | 예전 기본 문구 (한국어 / 영어) |
|---|---|
| 기본 앱 관리 (`Nav_Debloat`) | `등록된 기능 정보가 없습니다. 게시자 정보를 확인하세요.` / `No function metadata registered. Please check publisher.` |
| 윈도우 서비스 (`Nav_Services`) | `Windows 백그라운드 프로세스입니다.` / `Windows background service process.` |
| 시작 프로그램 (`Nav_Startup`) | `Windows 부팅 시 자동으로 시작되도록 등록된 프로그램입니다.` / `Registered application that auto-starts on Windows login.` |

B1. 화면별로 `전체 항목 수`, `예전 기본 문구 수`, `비율`을 기록한다. 기대: 기본 문구 비율이 크게 줄었다(서비스는 대부분 Windows가 제공하는 설명으로 채워짐).
B2. 기본 문구가 남은 항목은 이름을 최대 20개까지 적는다(설명 DB를 넓힐 때 쓴다).
B3. 화면마다 아무 항목이나 하나 골라 `자세히` (`Details`)를 누른다. 상세 패널의 출처 문구에 `Windows 제공 설명` (`Description provided by Windows`)이 있는 항목을 서비스 화면에서 하나 이상 찾는다. 확인 후 `상세 정보 닫기` (`Close Details`) 버튼으로 닫는다.
B4. 캡처: 세 화면 각각 한 장.

### C. 제거 버튼 글자

C1. 기본 앱 관리 화면의 각 행 오른쪽 버튼 이름이 `제거` (`Remove`)다. 빈 이름의 버튼이 없어야 한다. 버튼을 **누르지는 않는다**.
C2. 보안 및 그리드 화면(`Nav_Security`)에 항목이 있으면, 행의 버튼 이름이 `제거 프로그램 실행` (`Launch Uninstaller`)이다. 항목이 없으면 미확인으로 적는다.

### D. 언어 전환

D1. `Nav_Settings`에서 `English` 버튼을 누른다. 버튼 이름은 한국어 모드에서 `English`이다.
D2. 다음이 영어로 바뀌는지 확인한다.
- 사이드바 이름(예: `Boost Control`, `Windows Services`)
- 부스트 화면 제목과 상태 문구(`Will apply` 등)
- 윈도우 서비스와 시작 프로그램 화면의 상태와 버튼

Windows가 제공한 설명(B 항목)은 Windows 언어를 따르므로 한국어로 남는 것이 정상이다. 예전 기본 문구가 남은 항목은 영어로 바뀌어야 한다.

D3. 설정 화면의 언어 버튼 이름이 영어 모드에서 `Korean (Default)`와 `English`인지 확인한다.
D4. `Korean (Default)` 버튼을 눌러 한국어로 되돌린다. 사이드바가 다시 한국어인지 확인한다.
D5. 캡처: 영어 모드의 부스트 화면 한 장.

### E. 창 닫기와 트레이

E1. 창의 닫기(X)를 누른다(`WindowPattern.Close()`). 창이 사라지고 `Veloce` 프로세스는 계속 살아 있어야 한다.
E2. `Build\Standalone\Veloce.exe`를 다시 실행한다. 새 프로세스가 생기지 않고 기존 창이 다시 나타나야 한다(프로세스 수 1).
E3. 트레이 아이콘을 오른쪽 클릭해 `종료` (`Exit`)로 앱을 끈다.
- 트레이 아이콘은 작업 표시줄 알림 영역이나 숨겨진 아이콘(^) 안에 있고, 이름은 `Veloce`로 시작한다.
- 자동 조작이 안 되면 `미확인`으로 적고 사람에게 요청한다. 강제 종료는 하지 않는다.
- 종료되면 프로세스가 사라졌는지와 종료 코드(가능하면)를 기록한다.

## 5. 마무리

1. 앱이 아직 떠 있으면 E3 방법으로 끈다.
2. `%LOCALAPPDATA%\Veloce\config.json`을 `config.before.json`과 비교한다.
   - 기대: 차이 없음. 단, 같은 값을 다시 저장해 키 순서나 공백만 다른 것은 차이로 보지 않는다.
   - 값이 다르면 어떤 키가 다른지 적고, 앱을 다시 열어 **화면에서** 원래 값으로 되돌린 뒤 다시 비교한다.
3. 전원 관리 상태 3가지를 다시 저장해 시작 전과 비교한다(차이 줄 수).
4. 이번 점검 시간 동안의 로그에서 `[ERROR]`, `[WARNING]` 줄을 모으고, `crash.log`가 바뀌었는지 확인한다.

## 6. 보고서

결과 폴더에 `report.md`를 쓰고 터미널에도 요약을 출력한다.
- 환경: OS 빌드, 브랜치, `git log --oneline -1`
- 항목별 결과 표: A1~A9, B1~B4, C1~C2, D1~D5, E1~E3 (통과/실패/미확인, 근거)
- B 항목 숫자: 화면별 전체 수, 예전 기본 문구 수, 비율, 남은 항목 이름
- 설정 복원 결과: `config.json` 비교 결과
- 전원 관리 상태: 시작 전과 끝의 차이 줄 수
- 로그: ERROR/WARNING 줄, crash.log 변경 여부
- 캡처 파일 목록
- 발견한 문제와 재현 방법
