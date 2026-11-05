# Veloce 작업 규칙 (Claude Code)

C# .NET 8 WPF 앱. 앱 매니페스트가 `requireAdministrator`라서 테스트와 앱 실행은 관리자 권한 터미널에서만 한다.

## 코드를 바꾸거나 검증한 뒤에는 항상 실행용 exe까지 만든다

작업의 마지막 단계는 언제나 배포본 생성과 exe 실행 확인이다. 이 단계를 빼고 작업을 끝났다고 보고하지 않는다.

1. 실행 중인 Veloce를 먼저 종료한다(트레이 메뉴 "종료"). 켜져 있으면 exe를 덮어쓰지 못한다.
2. 저장소 루트에서 `.\Scripts\Publish.ps1` 을 실행한다. 빌드, 테스트, 배포본 두 개 생성을 한 번에 한다.
   - 테스트가 실패하면 `-SkipTests`로 우회하지 말고 실패부터 해결한다.
   - 스크립트 실행이 막히면 그 창에서만 `Set-ExecutionPolicy -Scope Process Bypass` 후 다시 실행한다.
3. 결과물을 확인한다.
   - `Build\Standalone\Veloce.exe`: 런타임 내장 단일 파일. 사용자가 실제로 실행하는 파일이다.
   - `Build\Release\Veloce.exe`: .NET 8 Desktop Runtime이 필요한 경량판.
4. `Build\Standalone\Veloce.exe`를 직접 실행해서 첫 화면이 뜨는지, 트레이 아이콘이 생기는지, 트레이 메뉴 "종료"로 정상 종료되는지(종료 코드) 확인한다.
5. 보고서에 exe 경로, 파일 크기, 생성 시각, 실행 확인 결과를 적는다.

사람이 직접 할 때는 저장소 루트의 `Veloce-Update.cmd`를 더블클릭하면 된다(`Scripts\Update-And-Run.ps1`). 관리자 권한 요청, `git pull`, 실행 중인 앱 종료 안내 후 다음을 자동으로 검사하고 `Build\verify\<시각>\report.txt`에 남긴다.
- 빌드 경고/오류, 테스트 통과/실패/건너뜀 개수 (`Publish.ps1`)
- 테스트 전후 전원 관리 옵션 3가지 비교, `%LOCALAPPDATA%\Veloce` 변경 여부(테스트 격리)
- 새 exe 실행: 창 표시 시간, 사이드바 12개 화면 자동 전환(AutomationId `Nav_<화면>`), 10초 안정성
- 이번 실행의 로그 ERROR/WARNING, crash.log 변경, 앱 실행 후 전원 관리 옵션
한국어/영어 전환과 트레이 동작은 자동 점검하지 않으므로 직접 확인한다.

다른 PC 배포 확인은 `Veloce-Sandbox.cmd`(`Scripts\Test-InSandbox.ps1`)로 한다. .NET이 없는 깨끗한 Windows 샌드박스에서 `Build\Standalone\Veloce.exe`를 실행하고 결과를 `Build\sandbox\result`에 남긴다.

`Build/`는 `.gitignore`에 들어 있다. exe는 커밋하지 않는다.
Windows가 아닌 환경(클라우드 등)에서는 exe를 만들거나 실행할 수 없으므로, 그 사실을 보고하고 Windows에서 이 단계를 해 달라고 요청한다.

## 검증 절차 (Windows)

1. 관리자 권한인지 확인한다. 커밋하지 않은 로컬 변경이 있으면 건드리지 말고 먼저 알린다.
2. 시작 전 전원 관리 상태를 파일로 기록한다: `powercfg /getactivescheme`, `powercfg /list`, `powercfg /query`.
3. `%LOCALAPPDATA%\Veloce`의 파일 목록과 수정 시각을 기록한다(테스트 격리 확인용).
4. 빌드: `dotnet build Veloce.sln -c Release` (경고, 오류 개수 기록)
5. 테스트: `dotnet test Tests/Veloce.Tests/Veloce.Tests.csproj -c Release --no-build`
   - 끝나면 전원 관리 상태 3가지와 `%LOCALAPPDATA%\Veloce`를 시작 전과 비교한다.
6. 앱 점검: `dotnet run --project Source/Veloce.App/Veloce.App.csproj -c Release`
   - 첫 화면, 트레이 아이콘, 12개 화면 전환, 한국어/영어 전환, 창 닫기 시 트레이로 숨기, 트레이 메뉴 "종료"
   - 점검 후 언어 설정을 원래대로(ko-KR) 되돌린다.
7. `%LOCALAPPDATA%\Veloce\Logs`의 최신 로그(ERROR, WARNING)와 crash.log 변경 여부를 확인한다. 앱 종료 후 전원 관리 상태를 다시 비교한다.
8. 위의 "실행용 exe 만들기"를 한다.

## 지켜야 할 것

- Skip 표시된 opt-in 테스트("Opt-in Real System Mutation Test")는 실행하지 않는다.
- 테스트를 Skip 처리하거나 삭제해서 통과시키지 않는다. 제품 버그면 제품 코드를, 테스트 기대값이 의도된 변경과 맞지 않으면 테스트를 고치고 이유를 설명한다.
- `%LOCALAPPDATA%\Veloce`의 사용자 데이터(games.json, config.json, Snapshots 등)는 지우거나 옮기지 않는다. 이상한 점은 보고만 한다.
- 화면 캡처는 Veloce 창만 찍는다. 다른 앱 창이 찍히면 바로 지운다.
- main에는 직접 푸시하지 않는다. 지정받은 작업 브랜치에만 커밋하고 푸시한다.
- 커밋 메시지는 커밋에 실제로 들어간 변경을 모두 설명해야 한다. 여러 수정을 나눠 커밋할 때는 스테이징 상태를 확인한다.
- XAML에 한국어 문구를 직접 적지 않는다. `Loc[...]` 키를 쓰고, 새 키는 한국어와 영어 사전에 모두 추가한다(FallbackValue와 주석은 예외).
- 버튼, CheckBox, ComboBox처럼 조작 가능한 컨트롤은 화면 낭독기용 이름이 있어야 한다. 내용이 문자열이 아니면 `AutomationProperties.Name`을 붙인다.

## 최종 보고에 넣을 것

검증 환경(OS 빌드, .NET SDK, 브랜치와 커밋), 빌드 결과, 테스트 통과/실패/건너뜀 개수, 고친 내용과 이유, 전원 관리 상태 비교, 테스트 격리 결과, 앱 점검 결과, 로그 확인 결과, exe 생성과 실행 확인 결과, 남은 문제.
