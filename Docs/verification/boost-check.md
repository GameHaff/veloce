# Veloce 실제 부스트, 화면 낭독기, 샌드박스 점검 (자동화용 지시서)

AI 에이전트(Codex, Claude Code 등)나 사람이 이 문서만 보고 수행할 수 있게 썼다.
`Docs/verification/ui-check.md`의 "0. 환경과 위치", "1. 절대 하지 말 것", "3. 사이드바 이동 방법"을 먼저 읽고 따른다.
단, 이 문서의 **2단계에서만** `⚡ 부스트 실행`과 `🔄 베이스라인 복원`을 **각 한 번** 누르는 것을 허용한다.

결과 폴더: `C:\dev\veloce\Build\verify\boost-<yyyyMMdd_HHmmss>\`

## 0. 준비

1. 관리자 권한 PowerShell인지 확인한다. 아니면 멈추고 알린다.
2. `C:\dev\veloce`에서 `git pull origin claude/fervent-pascal-fbjdkg`, `git log --oneline -1`을 기록한다.
3. Veloce가 실행 중이면 트레이 메뉴 `종료`로 끈다(강제 종료 금지).
4. 저장소 루트에서 `.\Scripts\Publish.ps1`을 실행한다(`-SkipTests` 금지). 빌드 경고/오류, 테스트 통과/실패/건너뜀,
   `Build\Standalone\Veloce.exe` 수정 시각을 기록한다. 테스트가 실패하면 멈추고 알린다.
5. 게임이 실행 중이 아닌지 확인한다(게임 목록에 등록된 게임이 떠 있으면 자동 부스트가 섞인다).

## 1. 기준 상태 기록 (`before`)

아래를 `state.before\`에 저장한다. 2단계에서 같은 방법으로 `state.boosted\`, `state.restored\`를 만든다.

| 파일 | 명령 |
|---|---|
| `active.txt` | `powercfg /getactivescheme` |
| `list.txt` | `powercfg /list` |
| `query.txt` | `powercfg /query` (CPU 코어 파킹 값 포함) |
| `registry.txt` | `reg query "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile" /v SystemResponsiveness` 와 `reg query "HKCU\Software\Microsoft\GameBar" /v AllowAutoGameMode` (값이 없으면 "없음"으로 기록) |
| `snapshots.txt` | `%LOCALAPPDATA%\Veloce\Snapshots\` 파일 목록(이름, 크기, 수정 시각). 읽기만 한다 |

`%LOCALAPPDATA%\Veloce\config.json`도 `config.before.json`으로 복사해 둔다.

## 2. 실제 부스트 → 복원

1. `Build\Standalone\Veloce.exe`를 실행하고 창을 기다린다. 언어는 한국어.
2. `Nav_Boost`로 이동한다. 프로필 `게이밍`, 항목 6개 모두 켜짐, 요약 `6개 적용 · 0개 건너뜀`인지 확인한다.
   다르면 화면에서 그렇게 맞춘다(끝나면 원래대로 되돌린다).
3. 각 항목의 `현재 값:`을 기록한다(`values.before`).
4. `⚡ 부스트 실행`을 **한 번** 누른다. 최대 60초 기다린다.
   - 현재 상태가 `부스트 활성`이 되는지
   - `마지막 부스트 결과`에 시각 · 전체 시스템 · 게이밍 프로필 · 적용/건너뜀/실패 개수, 항목별 결과가 나오는지
   - 실패 항목이 있으면 메시지 원문을 기록한다
   - 프로세스 우선순위는 게임이 없으므로 `건너뜀`이 정상이다
   - 항목의 `현재 값:`이 바뀌었는지 기록한다(`values.boosted`)
5. 상태를 `state.boosted\`에 기록한다. `before`와 비교해 무엇이 바뀌었는지 적는다
   (전원 계획, 코어 파킹, SystemResponsiveness, AllowAutoGameMode).
6. `🔄 베이스라인 복원`을 **한 번** 누른다. 최대 60초 기다린다.
   - 현재 상태가 `시스템 준비 완료` 또는 `복원 완료`가 되는지
7. 상태를 `state.restored\`에 기록하고 `before`와 비교한다.
   - **기대: 차이 0.** `powercfg` 3종, 레지스트리 2개 모두 부스트 전과 같아야 한다.
   - 차이가 있으면 바로 기록하고, `Nav_Snapshots` 화면에서 남은 스냅샷이 있는지 보고 그 화면의 복원을 한 번 시도한 뒤 다시 비교한다.
8. 트레이 메뉴 `종료`로 앱을 끄고(종료 코드 기록), 다시 실행한다.
   - `Nav_Boost`의 `마지막 부스트 결과`가 방금 결과로 남아 있는지
   - `%LOCALAPPDATA%\Veloce\last_boost.json`이 생겼는지(내용은 지우지 않는다)
9. 2단계에서 바꾼 설정(프로필, 스위치)이 있으면 화면에서 원래대로 되돌린다.

## 3. 화면 낭독기용 목록 갱신 (언어 전환)

지난 점검에서 영어로 바꾼 뒤 시작 프로그램 목록의 행은 보이지만 행 안의 글자(Text/Button)가 UI Automation에 비어 있었다.
행을 다시 만들지 않고 제자리에서 갱신하도록 고쳤으니 다시 확인한다.

1. `Nav_Startup`, `Nav_Services`, `Nav_Debloat` 화면을 한 번씩 열어 목록이 채워진 것을 확인한다.
2. `Nav_Settings`에서 `English` 버튼으로 영어로 바꾼다.
3. 세 화면 각각에서 첫 5개 행의 UI Automation 하위 요소(Text, Button 이름)를 읽는다.
   - 기대: 행 안의 Text와 Button 이름이 **비어 있지 않고 영어**다(예: `Details`, `Running`/`Stopped`, `Remove`).
   - Windows가 제공한 설명은 한국어로 남는 것이 정상이다.
4. `Korean (Default)` 버튼으로 한국어로 되돌리고, 같은 행을 다시 읽어 한국어로 바뀌었는지 확인한다.
5. 가능하면 Windows 내레이터(Ctrl + Win + Enter)로 영어 상태의 서비스 목록 한 줄을 읽어 보고 들은 내용을 적는다. 자동으로 못 하면 미확인으로 적는다.

## 4. 깨끗한 PC 확인 (Windows 샌드박스)

1. `C:\Windows\System32\WindowsSandbox.exe`가 있는지 확인한다.
   - 없으면 **켜지 말고**(재부팅이 필요하다) "샌드박스 꺼져 있음"으로 기록하고 이 단계를 끝낸다.
2. 있으면 저장소 루트의 `Veloce-Sandbox.cmd`를 실행한다. 샌드박스 창이 뜨고 안에서 Veloce가 실행된다.
   - 샌드박스 안의 권한 확인 창이나 "Windows의 PC 보호" 경고는 자동으로 누를 수 없을 수 있다. 3분 안에 결과가 없으면 사람에게 샌드박스 창에서 `예` / `추가 정보 → 실행`을 눌러 달라고 요청한다.
3. 3분 뒤 `C:\dev\veloce\Build\sandbox\result\run.txt`를 읽는다.
   - 기대: `.NET installed: False`, `Veloce started`, `Alive after 20s: YES`
4. `Build\sandbox\result\Logs\`가 있으면 로그의 `[ERROR]`, `[WARNING]` 줄을 모은다.
5. 샌드박스 창을 닫는다(샌드박스 안의 내용은 모두 사라진다. 사용자 PC에는 영향 없음).

## 5. 마무리

1. 앱을 트레이 메뉴 `종료`로 끈다.
2. `config.json`을 `config.before.json`과 비교한다(값 차이가 있으면 키 이름).
3. `powercfg` 3종과 레지스트리 2개를 다시 기록해 `before`와 비교한다(차이 0이어야 한다).
4. 점검 시간 동안의 `%LOCALAPPDATA%\Veloce\Logs\veloce_오늘날짜.log`에서 `[ERROR]`, `[WARNING]` 줄, `crash.log` 변경 여부를 확인한다.

## 6. 보고서

결과 폴더에 `report.md`를 쓰고 요약을 출력한다.
- 커밋, Publish 결과, exe 생성 시각
- 2단계: 부스트 결과(항목별 상태와 메시지), `before`/`boosted`/`restored` 비교 표(전원 계획, 코어 파킹, SystemResponsiveness, AllowAutoGameMode, `powercfg` 차이 줄 수), 재시작 후 기록 유지 여부
- 3단계: 화면별 행 하위 요소 원문(영어/한국어), 통과/실패
- 4단계: 샌드박스 사용 가능 여부, `run.txt` 원문, 로그 결과
- 설정·전원·로그 최종 비교, 캡처 목록(Veloce 창만), 발견한 문제와 재현 방법
