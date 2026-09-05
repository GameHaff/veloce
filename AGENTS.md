# Veloce Codex Development Rules

Veloce는 C# / .NET 8 / WPF 기반 Windows 게임·시스템 최적화 앱이다. 시스템 안전성, 복원 가능성, 사용자 데이터 보존을 성능 개선보다 우선한다. 이 규칙은 저장소 전체에 적용한다. 구체적인 작업 범위와 사용자의 명시적 지시를 따르고, 감사 요청을 임의의 제품 기능 수정으로 확대하지 않는다.

## 작업 시작과 Git 안전

1. 실제 작업 경로와 worktree를 확인한다. `git status`, `git diff`, `git diff --cached`, `git branch -vv`, `git remote -v`로 branch/upstream과 staged/unstaged/untracked 변경을 확인한다.
2. `git fetch origin` 후 현재 branch/upstream과 `origin/main`의 차이를 조사한다. fetch 실패를 최신 상태 확인 성공으로 취급하지 않는다.
3. 사용자 로컬 변경을 식별·보존한다. 수정할 파일의 시작 상태를 기록하고 작업 후 비교한다. 다른 worktree에서 사용 중인 브랜치를 강제로 전환하지 않는다.
4. 관련 코드와 테스트를 조사해 원인을 확인한 뒤 최소 범위만 수정한다. 기존 변경을 되돌리거나 출처를 모르는 변경을 함께 커밋하지 않는다.

금지:

- `git reset --hard`, `git clean -fd`, 모든 force push (`--force-with-lease` 포함).
- 사용자 작업 덮어쓰기, 충돌 자동 폐기, 허가받지 않은 history rewrite.
- 무조건적인 pull/rebase/stash, `git add .`, `git add -A`.
- 검증되지 않은 코드의 자동 commit/push.

`Scripts/git-watch-sync.ps1`은 Git 쓰기 없이 상태 감지만 수행하는 형태를 유지한다. 실시간 자동 pull/stage/commit/push를 복구하지 않는다. legacy `Scripts/git-autosync.ps1`을 Codex 작업 중 실행하지 않는다. 최신 workflow는 `Docs/DEVELOPMENT_SETUP.md`를 따른다.

## 수정과 검증

- 버그 또는 동작을 수정할 때 재현 가능한 regression test를 추가하거나 보강한다. 테스트는 잘못된 동작에서 실패해야 한다. 문서 감사에서는 제품 코드를 고치지 말고 근거와 완료 기준을 `Docs/TODO.md`에 기록한다.
- 관련 regression test 후 다음 명령을 각 종료 코드가 성공한 경우에만 이어서 실행한다.

```powershell
dotnet restore Veloce.sln
dotnet build Veloce.sln -c Release --no-restore
dotnet test Tests/Veloce.Tests -c Release --no-build
git diff --check
git diff
git diff --cached
git status
```

- PowerShell에서 이전 명령의 실패가 다음 명령을 자동 차단한다고 가정하지 않는다.
- 기존 Skip 수와 이번에 추가된 Skip을 구분한다. 테스트 실패를 새 Skip, 필터 제외, assertion 약화, 빈 catch 또는 예외 무시로 숨기지 않는다.
- 테스트가 멈추면 완료로 취급하지 않는다. 제한 시간을 두고 실행 순서와 실패 원인을 진단한다. 이전 실행의 성공을 현재 실행의 성공으로 보고하지 않는다.
- 테스트 안전 전제 조건이 충족되지 않으면 사용자 환경에서 위험한 테스트를 실행하지 않는다. 안전한 격리 환경을 사용하거나 실행하지 못한 검증과 원인을 명시한다. 이 경우 전체 테스트 성공을 주장하거나 commit/push gate를 우회하지 않는다.

## 시스템 변경과 복원

- 모든 시스템 변경 전 snapshot이 필수다. 각 항목의 실제 `BeforeValue`, 대상 identity, 존재 여부와 필요한 타입 정보를 확보하고 **디스크에 성공적으로 저장한 뒤** mutation한다. 빈 snapshot 저장만으로 충분하다고 간주하지 않는다.
- 조회 실패, BeforeValue 미확보, snapshot persistence 실패 시 mutation하지 않는다. 이미 변경했다면 추가 mutation을 멈추고 기록된 상태로 안전한 rollback을 시도한다.
- restore는 optimizer 등록 순서에만 의존하지 말고 **실제로 수행한 변경의 역순**으로 처리한다. 부분 변경·검증 실패 항목도 변경 여부를 잃지 않아야 한다.
- restore 이후 실제 시스템 값을 다시 확인한다. 복원할 수 없는 optimization을 자동 실행하거나 복원 가능하다고 표시하지 않는다.
- persistence failure를 로그·결과·UI에서 숨기지 않는다. 메모리와 디스크 상태가 다르면 명시하고, Save 실패나 rollback 실패를 성공으로 표시하지 않는다.
- `RecoveryRequired`를 임의로 false로 바꾸지 않는다. 필요한 시스템 restore 검증에 성공한 경우에만 해제한다. 복원은 성공했지만 상태 저장이 실패했다면 `IsRestored=true`, `RecoveryRequired=false`, `PersistenceFailed=true`를 독립적으로 보존하고 UI 완료로 표시하지 않는다. 정상 active session, unrestored session, 비정상 종료, rollback failure, persistence failure를 구분한다.
- 프로세스를 PID만으로 식별하지 않는다. PID와 StartTime, executable identity/path를 확인하고 조회 실패나 PID 재사용에서 안전하게 중단한다.
- Registry 값의 부재를 임의의 기본값으로 바꾸어 저장하지 않는다. 원래 값이 없었으면 복원 시 값 삭제가 필요할 수 있다. key/value kind와 대상 hive도 보존한다.

## 테스트 데이터와 실제 Windows 환경 보호

- Snapshot 테스트는 production `%LOCALAPPDATA%\Veloce\Snapshots`를 저장소로 사용하지 않는다. production 데이터 읽기·수정·삭제를 테스트 fixture로 대체하지 않는다.
- 테스트별 temp directory 또는 injected storage path를 사용한다. SnapshotEngine뿐 아니라 설정, 게임 프로필, localization, 로그, startup storage도 사용자 데이터와 분리한다.
- `base.SaveSnapshot()`를 호출하는 fake/subclass도 실제 파일 쓰기로 취급한다. 기본 생성자와 static 경로 초기화의 부작용을 확인한다.
- `finally`, `IDisposable` 또는 `IAsyncLifetime`으로 성공·실패 시 cleanup을 보장한다. 생성 직후부터 테스트 소유 경로/ID를 추적하고, 사용자 파일이나 출처 불명의 잔여 파일은 삭제하지 않는다.
- 여러 테스트 프로세스, 앱 실행, 여러 worktree 사이에도 경로를 공유하지 않는다. assembly 내 병렬 실행 비활성화만으로 격리가 해결되었다고 간주하지 않는다.
- 테스트 목적으로 사용자의 실제 Registry, BCD, Power Plan 또는 시스템 설정을 변경하지 않는다. unit test는 fake backend를 사용한다. 실제 Windows 변경 검증은 복구 가능한 별도 VM/테스트 장비에서 명시적인 manual validation으로 수행한다.

## WPF, 비동기 작업, 리소스

- getter-only property와 localization indexer에 TwoWay binding을 사용하지 않는다. 표시용 binding은 필요한 Mode를 명시한다. 기존 Dashboard/Snapshots OneWay 수정과 startup/binding regression을 보존한다.
- UI thread에서 장시간 I/O, process 대기, blocking wait를 수행하지 않는다. event 외의 async void를 피하고 비동기 command의 오류·재진입·취소를 관리한다.
- background task를 추적해 예외를 관찰하고 종료 시 cancel/await/dispose한다. 이벤트 구독도 해제한다.
- Process, RegistryKey, ServiceController, native handle, timer, CancellationTokenSource의 소유권과 해제를 명확히 한다. 외부 프로세스는 stdout/stderr, timeout, 종료 코드와 취소를 처리한다.
- startup, single-instance activation, 권한 상승, single-file publish를 변경하면 해당 실제 실행 경로를 별도로 검증한다. unit test 성공만으로 실제 재시작 복원을 검증했다고 보고하지 않는다.

## Commit / Push gate

요청 범위 완료, 관련 regression과 Release build 및 전체 test 성공, 신규 regression 없음, diff 검토 완료, conflict 없음, 원격 최신 상태 확인이 모두 충족된 경우에만 commit/push한다.

- 필요한 파일만 정확한 경로로 `git add -- <file1> <file2>` 한다.
- staged diff를 확인하고 생성물·Publish 산출물·로그·임시 파일·테스트 사용자 데이터·민감정보가 포함되지 않았는지 검토한다.
- Conventional Commit 형식으로 커밋한다.
- push 직전에 `git fetch origin`을 다시 실행하고 **현재 브랜치의 정확한 upstream**과 비교한다. 원격 변경을 통합했다면 최종 통합 코드에서 검증을 반복한다.
- 조건 미충족 시 변경을 보존하고 commit/push하지 않는다. main 병합은 작업 브랜치 push와 별도 행위로 구분한다.

최종 보고에는 branch/HEAD, 원인과 수정 범위, 보존 확인, 검증 명령·종료 결과·Skip 수, commit hash, push 대상과 결과, 남은 문제 및 다음 작업을 포함한다.
