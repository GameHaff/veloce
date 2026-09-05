# Veloce Engineering TODO

감사 기준: 2026-09-05, `codex/safe-git-workflow` / `ab31d316e0c1aca7af732de8d1b668ce0e616b9f`.

최초 변경은 개발 규칙과 감사 문서 작성이었다. 아래 감사 근거는 당시 상태이며, 후속 해결 여부는 바로 아래 현재 상태와 각 항목의 상태 표시를 따른다. 코드로 확인한 사실, 영향에 대한 추론, 아직 수행하지 않은 검증을 구분한다. 사용자 production snapshot을 열거나 삭제해서 테스트하지 않는다.

## Integrated Stability Work Progress — 2026-09-05

작업 시작 HEAD: `c188b39aa182a3a840d44aca43d526ba45d1eeae` (`fix: make single-instance shutdown nonblocking`). 이 절은 장시간 안정성 작업의 재개 지점이다.

- **Checkpoint 1 — COMPLETE:**** Prepare 단계에서 SnapshotItem에 deterministic resource identity를 기록하고 durable 저장한다. 더 최신 active snapshot이 같은 resource를 보유하면 오래된 restore를 `SupersededResource` reason으로 차단한다. 최신 snapshot이 먼저 복원된 뒤에만 이전 snapshot을 복원할 수 있다. item-level restore 계약을 구현한 optimizer는 반복 item을 실제 기록 역순으로 받으며, 계약 없는 중복 item은 복원 없이 `IncompleteMutationJournal`로 차단한다. identity 없는 legacy record는 추측 복원하지 않는다.
- **Checkpoint 1 commit:** `771befc fix: arbitrate overlapping snapshot restores` (origin push 완료).`r`n- **Checkpoint 1 검증:** Release build 성공. 전체 기본 suite `165 total / 151 passed / 0 failed / 14 skipped`; 새 Skip 0. `SnapshotArbitrationTests` 6개를 추가했다. fake/temp snapshot storage만 사용했으며 실제 Windows mutation은 실행하지 않았다.
- **다음 시작 checkpoint:** Checkpoint 2 — versioned schema, migration, corrupt/future record quarantine 및 storage filename validation.
- **현재 working tree:** clean. standalone publish/smoke test는 모든 checkpoint 완료 후 최종 HEAD에서 한 번 수행한다.

## Recovery 상태와 lifecycle 실패 전파 — 2026-09-05 (최신 상태)

시작 HEAD: `5d2f08fd833bf635e2e269b8b7b31b53c909186a`, branch: `codex/safe-git-workflow`. 이 절이 아래 이전 감사/검증 기록보다 우선한다.

### 완료한 구현과 결정

- **P1-06의 상태 분류와 UI 실패 전파 구현:** SnapshotRecord에 additive `RecoveryReasons` flags, `PersistenceFailed`, owner PID/StartTime UTC/executable path를 추가했다. 기존 필드, durable token, BeforeValue 저장 순서, 실제 mutation stack 역순 rollback은 유지한다.
- `RecoveryRequired`는 미해결 시스템 복원을, `PersistenceFailed`는 마지막 저장 실패를 나타낸다. rollback/restore 검증 성공 후 저장만 실패하면 IsRestored=true, IsActive=false, RecoveryRequired=false, PersistenceFailed=true다. UI는 완료/Idle로 전환하지 않으며 재시도는 저장만 수행한다. 복원 자체도 실패하면 두 failure를 함께 유지한다. BoostSummary.PersistenceFailed는 해당 실행 중 발생한 저장 실패도 계속 보고한다.
- 원인은 적용 실패, rollback 실패, restore 실패, 저장 실패, optimizer 누락, 불완전 journal, owner 종료/조회 불가, legacy 원인 미확인으로 구분한다. 성공한 시스템 복원은 해결된 reason을 지우고 저장 실패는 별도로 다시 기록한다. 누락 optimizer와 BeforeValue/복원 정보가 없는 journal은 성공 처리하지 않는다.
- startup은 owner PID + StartTime + executable path를 확인한다. 살아 있는 동일 owner의 정상 active 기록은 recovery 대상이 아니다. owner 종료는 **미복원 상태로 소유 프로세스 종료**이지 확정 crash가 아니다. 접근 실패는 조회 불가, 새 필드 없는 legacy는 원인 미확인이다. 조회 과정에서 원본 JSON을 자동 migration/save하지 않는다.
- `SnapshotEngine.GetAllSnapshots`는 현재 instance의 저장 실패 메모리를 같은 ID의 오래된 disk record 위에 반영한다. GetSnapshot은 durable disk 조회 의미를 유지한다. 디스크 쓰기 자체가 실패하므로 새 failure를 재시작 후에도 반드시 저장할 수 있다고 보장하지 않는다.
- MainViewModel의 자동/수동 Boost, 게임 종료 Restore, 개별 snapshot/전체/복구 command는 Task 결과를 확인하는 공통 경로를 사용한다. VM 내부 gate로 transaction을 직렬화한다. 실패 시 Error/RecoveryRequired 및 오류 안내를 유지한다. optimizer 단위 복구 버튼도 관련 snapshot 전체를 복원하여 다른 item을 잘못 완료 처리하지 않는다.
- SnapshotsView는 게임/프로세스/생성 시각/현재 상태/복구 필요/한국어 reason/저장 실패와 상세 item을 표시한다. Dashboard에서 확인 필요 세션 수와 복구·저장 재시도를 안내한다. 미복원 snapshot dismiss는 거절한다.
- 모든 복구 후보를 최신 순으로 표시/처리한다. 같은 이름의 최신 한 건만 골라 오래된 실패를 숨기지 않는다. 이미 정상 복원된 기록은 복구 후보에서 제외한다. 관련 없는 정상 active session이 남으면 정상 Idle 대신 active 상태를 유지한다.
- AGENTS.md는 시스템 복원과 저장 성공을 독립적으로 표현한다는 사용자 요구에 맞춰 해당 문장만 정정했다.

### 검증 상태

| 검증 | 결과 |
| --- | --- |
| `dotnet restore Veloce.sln` | exit 0 |
| `dotnet build Veloce.sln -c Release --no-restore` | exit 0, 오류 0; 전체 재컴파일 기존 경고 17, 마지막 증분 build 기존 경고 3 |
| `dotnet test Tests/Veloce.Tests -c Release --no-build` | exit 0, **총 146 / Passed 132 / Failed 0 / Skipped 14** |
| baseline 대비 | 총 125 → 146, recovery/lifecycle/WPF 회귀 case 21개 추가, 새 Skip 0 |

추가 회귀: restored 제외, live/ended/unknown/부분 identity owner 및 PID reuse, legacy JSON 보존, rollback reason reload, rollback+save failure, missing optimizer core/UI, 자동 Boost/Restore 실패, 복원 성공+저장 실패 재시도, startup 성공/실패, 여러 snapshot, legacy 빈 journal/BeforeValue 누락, 실제 WPF 복구 행의 독립 상태 및 command binding. fixture storage/fake optimizer를 사용했으며 `VELOCE_WINDOWS_INTEGRATION` opt-in이 없는 기본 suite만 실행했다. production LocalAppData, Registry, Power Plan, BCD 등 native Windows mutation은 실행하지 않았다.

첫 전체 실행은 WPF fixture가 남긴 SafeMode와 종료된 Dispatcher 때문에 recovery 테스트 7개가 순서 의존적으로 실패했다. IsolatedTest가 SafeMode를 복구하고 ViewModel의 UI dispatch를 명시적으로 주입하도록 고쳤다. 이후 추가 owner test fixture의 저장 누락 1건도 수정했으며, assertion/제품 실패를 숨기지 않고 위 최종 전체 결과로 재검증했다.

### 남은 제한과 다음 작업

- schema version/migration/quarantine, 손상/미래 버전 record의 엄격한 유효성 검증은 P2-01 미완료다. 기록되지 않은 과거 mutation의 BeforeValue를 추측하지 않는다. 일부 기존 optimizer의 Skipped 반환은 이미 baseline/프로세스 종료와 잘못된 입력을 함께 표현하므로 더 명시적인 restore 결과 계약과 VM 검증이 필요하다.
- 동일 resource의 최신 active snapshot이 있는 오래된 restore는 차단하고 최신 snapshot부터 restore하도록 arbitration을 구현했다. item-level restore 계약 없는 중복 optimizer item도 안전하게 차단한다. 프로세스 간 동시 write/복구 ownership과 schema migration·quarantine은 P2-01 후속 범위다.
- owner 종료와 crash를 확정 구분하는 clean-shutdown marker는 없으며, 정확히 확인할 수 없는 원인을 UI에서 단정하지 않는다. P1-05의 single-instance IPC와 해당 listener의 non-blocking shutdown은 구현했지만, 앱 전체 P2-02 lifecycle cancel/await/dispose는 미완료다.
- 실제 Windows VM에서 권한/단일 파일 배포/강제 종료 후 복구(P1-07), installer/release packaging은 실행·구현하지 않았다.

## Durable mutation transaction 구현 및 검증 — 2026-09-05 (이전 완료 기록)

작업 시작 HEAD는 `cbe68fe1bd67a6817f74db4615e32585087556b1`이다. **P1-03의 제품 transaction 핵심과 P1-04의 현재 production optimizer 1회 실행 경로를 해결했다.** 아래 최초 감사의 줄 번호와 구현 설명은 당시 코드에 대한 기록이며 이 절의 상태가 우선한다.

### 구현한 invariant와 실패 처리

- `IOptimizer` 실행을 `PrepareAsync`와 `ApplyAsync(OptimizationPreparation)`로 분리했다. Prepare는 실제 BeforeValue, 대상 identity, 원래 값 존재 여부와 Registry kind를 `SnapshotItem`에 기록한다. `BoostEngine`은 optimizer/item identity와 restorable 상태를 검증하고 `SnapshotEngine.SaveSnapshot`이 성공한 뒤에만 내부 durable token을 활성화한다. token 없는 직접 Apply는 mutation 전에 거부된다.
- durable pre-apply record에 `BeforeValueCaptured`와 `MutationMayHaveOccurred`를 함께 저장한다. mutation 직후 post-state 저장 전에 프로세스가 종료되어도 재시작 restore가 해당 item을 보수적으로 복원한다. 두 필드는 additive JSON 필드다. 기존 snapshot은 기본 false로 읽히며, 기존 `IsMutated=true` 항목의 복원은 유지된다.
- initial/BeforeValue/post-mutation/final/rollback-state 저장 실패를 `BoostSummary.PersistenceFailed`에 유지한다. initial 또는 BeforeValue 저장 실패 시 Apply 호출은 0회다. post-mutation 저장 실패는 즉시 실제 적용 stack을 rollback한다. rollback 성공 뒤 상태 저장 실패는 시스템 복원 상태와 persistence failure를 함께 유지하며, rollback 실패는 `RecoveryRequired=true`, `IsActive=true`, `IsRestored=false`를 유지한다.
- rollback은 등록 목록이 아니라 실제 mutation stack을 역순으로 순회한다. `A 성공 → B 성공 → C 무변경 실패`는 `B → A`, C가 부분 mutation을 기록하거나 Apply에서 예외가 발생하면 `C → B → A`다. 재시작 restore도 snapshot item 기록 순서의 역순을 사용한다. 복구할 category에 대응하는 optimizer가 없으면 성공으로 표시하지 않는다.
- `MainViewModel`의 단일 Apply/Restore는 직접 optimizer 호출을 제거하고 같은 `BoostEngine` transaction을 사용한다. 단일 실행 저장/복원 실패는 UI error로 전달한다. 자동 game lifecycle의 summary/restore 실패 상태 전파는 P1-06에 남아 있다.

### Production optimizer 감사 결과

| optimizer | BeforeValue / 부분 mutation / restore 상태 |
| --- | --- |
| PowerPlan | 실제 active scheme GUID와 실제 열거된 target만 저장한다. `powercfg /list` 실패 시 존재하지 않을 수 있는 fallback GUID를 만들지 않는다. native set 성공 직후 mutation을 표시하고 검증 실패도 원래 GUID 복원 대상이다. |
| CoreParking | active scheme GUID와 AC min-core 값을 저장한다. 첫 PowerWrite 성공 즉시 mutation을 표시하므로 이후 scheme 활성화/검증 실패도 복원한다. |
| Registry | HKLM SystemResponsiveness의 값 부재, 정수 값과 RegistryValueKind를 저장한다. 원래 값이 없으면 복원 시 삭제하고, 기존 값은 원래 kind로 쓴 뒤 검증한다. |
| GameMode | HKCU GameBar의 값 부재, 정수 값과 kind를 저장한다. key 자체가 없거나 접근 불가하면 생성/mutation하지 않고 실패한다. 원래 값 부재는 삭제로 복원한다. |
| ProcessPriority | PID 외 StartTime과 executable path, 원래 priority를 저장하며 Apply와 Restore 모두 identity를 재검증한다. fake backend 경로는 실제 process handle이나 priority를 변경하지 않는다. |
| TimerResolution | 성공한 NtQuery 값과 요청 값을 저장하고, Apply 성공 직후 mutation을 표시한다. Restore는 다른 프로세스의 전역 timer 상태를 덮어쓰지 않고 Veloce의 특정 요청을 revoke한다. BeforeValue는 audit/recovery 정보이며 전역 값 강제 설정에는 사용하지 않는다. |
| Memory | working-set trim은 신뢰할 수 있게 역연산할 수 없어 production 등록 목록에 없으며 transactional Prepare는 Unsupported, Apply는 mutation 없이 실패한다. |
| HAGS / HPET / BCD | `ISystemAudit` query-only 목록이며 mutation transaction에 포함되지 않는다. |

### 이번 검증

| 검증 | 결과 |
| --- | --- |
| fake transaction 회귀 suite | 17 / 17 통과 |
| `dotnet restore Veloce.sln` | exit 0 |
| `dotnet build Veloce.sln -c Release --no-restore` | exit 0, 오류 0, 기존 경고 14 |
| `dotnet test Tests/Veloce.Tests -c Release --no-build` | exit 0, **총 125 / Passed 111 / Failed 0 / Skipped 14** |
| baseline 대비 | 총 116 → 125, durable/rollback 회귀 9개 추가, 새 Skip 0 |

기본 suite는 이전 격리 구조를 유지하며 실제 WindowsIntegration 14개는 opt-in 상태로 실행되지 않았다. 사용자 LocalAppData snapshot/config/profile/log, Registry, Power Plan, BCD를 읽거나 변경해 이번 결과를 만들지 않았다. 실제 native adapter와 crash/restart 전체 동작은 P1-07의 disposable Windows VM 수동 검증으로 남는다.

### 남은 제한

- 현재 production 목록은 optimizer마다 한 transaction에 한 item을 생성한다. 동일 optimizer 중복 등록·다회 mutation·한 optimizer의 다중 독립 item을 일반화한 journal/restore 계약은 아직 없다.
- 새 intent 필드가 없는 구형 snapshot에서 과거 mutation과 post-save 사이에 이미 crash가 발생했다면 당시 기록되지 않은 변경을 사후 복원할 수 없다. schema version/migration/reason 모델은 P2-01에 남아 있다.
- `RecoveryRequired`의 원인 분류와 disk/memory 불일치 UI, 자동 boost/exit lifecycle의 실패 성공 표시 문제는 P1-06에 남아 있다.
- native Registry/Power/Timer 호출 자체의 idempotency와 권한/OS별 동작은 unit test로 실제 시스템을 변경하지 않았으므로 P1-07 VM 검증 전에는 완료로 보지 않는다.

## 테스트 격리 구현 및 검증 — 2026-09-05 (현재 상태)

작업 branch는 `codex/safe-git-workflow`, 구현 시작 HEAD는 `ab31d31`이다. 아래 이전 체크포인트의 runtime test 보류 사유는 이번 기본 suite에 대해 해결했다. 기존 감사 본문은 이력으로 보존한다. P1-03 이후 제품 안전성 문제와 실제 VM 복원 검증까지 해결했다는 뜻은 아니다.

### 완료한 변경과 기술적 결정

- **P1-01 해결:** `SnapshotEngine(string storageDirectory)`를 추가했다. `StorageDirectory`는 정규화된 instance 경로이며 Save/Get/List/Delete 모두 이 경로를 사용한다. parameterless production constructor는 기존 `%LOCALAPPDATA%\Veloce\Snapshots`로 위임한다. 테스트 감지 flag/환경변수로 snapshot 경로를 선택하지 않는다. 경로 실패 시 production 경로로 fallback하지 않는다.
- 모든 Snapshot 테스트와 기존 live 테스트, `FailingSnapshotEngine`, `MockSnapshotEngine`에 explicit path를 전달한다. `base.SaveSnapshot()`도 이 경로만 사용한다. Snapshot schema, `IsActive`/`IsRestored`/`RecoveryRequired`/`PersistenceFailed`, Boost rollback 및 reverse restore 알고리즘은 변경하지 않았다.
- `IsolatedTest`는 xUnit case마다 `TestDirectory`를 생성한다. 경로는 `%TEMP%\Veloce.Tests\<GUID>`이며 Snapshot/config/profile/startup fixture를 그 안에 둔다. 성공/실패 모두 IDisposable로 정확히 소유한 GUID 디렉터리만 정리한다. cleanup IO/권한 실패는 stderr에 기록하고 원래 assertion 실패를 대체하지 않는다. 강제 testhost 종료까지 cleanup을 보장하지는 않는다.
- config는 instance `ConfigurationStore`를 기존 static facade에 명시적으로 주입한다. Logger는 in-memory sink를 주입하며 static 초기화 자체가 production 디렉터리를 생성하지 않는다. fixture 종료 시 이전 의존성을 돌려놓는다. snapshot 경로는 instance별로 독립적이며, config/log/WPF의 기존 singleton 때문에 assembly 병렬화 금지는 유지한다.
- `GameProfileRepository`와 `StartupManager`의 storage path도 주입 가능하다. localization missing-key 기록은 Logger sink로 전달한다. production에서는 일반 `veloce_yyyyMMdd.log`에 `Localization` source로 남으며 별도 `localization.log` 직접 쓰기는 하지 않는다.
- MainViewModel에 초기화 scheduler를 주입하고 MainWindow에 ViewModel을 전달할 수 있게 했다. production constructor는 기존 지연 background 초기화를 유지한다. 화면/binding 테스트에서는 scheduler를 실행하지 않아 hardware/discovery/preload/autoboost가 시작되지 않는다. 기존 12개 view 검증은 유지하고 STA thread timeout은 실패로 검증한다.
- **P1-02 기본 suite 해결:** 아래 표의 기본 실행 경로를 fake/주입 경로로 전환했다. 위험 테스트 삭제, assertion 약화, 예외 숨김, 새 Skip 추가는 하지 않았다.

### 실제 Windows backend 조사 및 실행 전 확인

| 경로 | 기본 unit test에서의 처리 | 남은 실제 검증 |
| --- | --- | --- |
| Power Plan / powercfg / Registry / GameMode / CoreParking / Timer / BCD audit | 실행하는 BoostEngine에는 기존 IOptimizer injection으로 fake만 전달. production 등록 순서 테스트는 생성/ID만 검사하며 Apply/Audit/Restore를 호출하지 않음 | 기존 WindowsIntegration 또는 P1-07의 disposable VM manual validation |
| Process priority | IProcessPriorityBackend / IProcessPriorityTarget fake로 PID·StartTime·exe·priority query/set을 검증. 실제 cmd.exe 생성 및 testhost priority 변경 제거 | native adapter는 VM에서 검증 필요 |
| Cleaner / Shader Cache | ICleanerModule fake, TempCleaner는 fixture 디렉터리만 scan. 선택 모듈 호출 횟수/비선택 미호출/삭제량 assertion 추가 | 실제 cache/recycle-bin 삭제는 실행 안 함 |
| Services | raw service inventory delegate로 고정 fixture 전달, 기존 classification 수행 | ServiceController native query/start/stop 실행 안 함 |
| Debloat / PowerShell | raw package query output delegate 주입, 기존 parsing/classification 수행 | Get-AppxPackage/Remove-AppxPackage 실행 안 함 |
| Startup / Security | fake scanner 반환 및 startup storage 주입 | Registry/실제 startup 폴더/process enumeration/서비스 mutation 실행 안 함 |
| Game discovery | IGameScanner fixture, 임시 executable과 격리 profile 저장소 | 실제 launcher/Registry/Roblox 탐색은 opt-in 대상 |
| WPF startup | ViewModel 및 deferred scheduler 주입, 뷰 렌더링/binding 검증 유지 | production BackgroundInitializationManager 및 hardware start는 실행 안 함 |

기본 테스트에서 parameterless SnapshotEngine/GameProfileRepository/MainViewModel/MainWindow 사용이 없음을 source regression으로 검사하고, 모든 test class가 격리 fixture를 설치하는지도 검사한다. 기본 suite의 production snapshot/config/profile/log 파일 read/write/delete는 제거했다. production 폴더의 파일 수나 내용을 읽어 비교하거나 사용자 데이터/Registry/Power Plan/BCD를 직접 변경해 검증하지 않았다. 이는 의존성 구조와 호출 경로 조사에 근거한 확인이며 OS 전체 I/O tracing을 수행한 것은 아니다.

추가 발견: 기존 CleanerSelectionTests는 production CleanerEngine을 호출했지만 selector `Shader Cache`가 실제 module name `GPU & DirectX Shader Cache`와 달라 당시 실제 삭제가 일어났다고 단정할 수 없다. 이번에는 fake 이름을 일치시켜 선택/비선택 동작을 실제 assertion으로 검증한다.

### Unit / integration / manual 실행 구분

- 기본 명령은 아래 검증 표 그대로다. `VELOCE_WINDOWS_INTEGRATION` opt-in 환경변수가 없는 상태에서 실행했다.
- 기존 Skip 14개는 `WindowsIntegrationFact`와 `Category=WindowsIntegration`으로 명시했다. 기존 제외 사유와 기본 Skip 수 14개를 유지한다. 새로 제외한 테스트는 0개다.
- 실제 integration 실행은 **별도 disposable Windows VM에서만**, VM snapshot 확보 후 아래처럼 명시적으로 opt-in한다. 사용자 PC/일반 CI profile에 이 환경변수를 영구 설정하지 않는다. 이 명령은 이번 작업에서 실행하지 않았다.

```powershell
# Disposable VM only: changes real Windows state inside the VM.
$env:VELOCE_WINDOWS_INTEGRATION = 'I_ACCEPT_DISPOSABLE_VM_MUTATIONS'
try {
    dotnet test Tests/Veloce.Tests -c Release --filter 'Category=WindowsIntegration'
} finally {
    Remove-Item Env:VELOCE_WINDOWS_INTEGRATION
}
```

- 기존 live 테스트에는 baseline 강제 지정과 실패 cleanup 한계가 남아 있다. 테스트 성공과 관계없이 VM을 원래 snapshot으로 되돌린다. 이 opt-in 경로는 기본 suite의 통과 조건이 아니며 자동 실행하지 않는다.
- 앱 강제 종료/재시작 후 시스템 값 실제 원복은 P1-07의 별도 manual validation이며 미완료다.

### 최종 검증 결과

| 검증 | 결과 |
| --- | --- |
| `dotnet restore Veloce.sln` | exit 0 |
| `dotnet build Veloce.sln -c Release --no-restore` | exit 0, 오류 0; 마지막 증분 build 기존 경고 4개 (직전 app 재컴파일 포함 build 경고 18개) |
| `dotnet test Tests/Veloce.Tests -c Release --no-build` | exit 0, **총 116 / Passed 102 / Failed 0 / Skipped 14** |
| 신규 regression | SnapshotIsolationTests 8개 + process-exited branch 1개 = 9개 추가 |
| Skip 기준 | 기존 14 → 현재 기본 실행 14, 새 Skip 0 |
| git 검토 | diff/check, 기존 workflow·Dashboard/Snapshots·Snapshot model·Boost transaction 보존 확인; 생성물/로그/임시 스크립트는 제외 |

최초 runtime 시도는 100 pass / 1 fail / 14 skip이었다. 기존 종료 프로세스 테스트가 원래 PID lookup failure 경로를 검증했는데 fake가 HasExited 경로를 탔기 때문이다. 기존 assertion을 유지하고 process table에서 사라진 경우로 fixture를 맞췄으며, 남아 있지만 종료된 target 경로는 별도 1개 테스트로 추가했다. 이후 위 최종 결과로 통과했다.

로컬 검증 로그: ignored `TestResults/CodexAudit/isolation-restore.log`, `isolation-build.log`, `isolation-tests.log`. 기존 AGENTS.md 규칙은 그대로 보존했으며 이번 구현은 명시적 dependency injection과 테스트 안전 규칙을 따른다. 모든 gate 검토 후 이 문서와 AGENTS.md 및 구현을 함께 commit/push한다. 실제 commit hash는 `git log -1`과 최종 보고에서 확인한다.

### 변경 파일 범위

- Core: `Snapshot/SnapshotEngine.cs`, `Configuration/AppConfig.cs`, `Logging/Logger.cs`, `Localization/LocalizationManager.cs`.
- App: `MainWindow.xaml`, `MainWindow.xaml.cs`, `ViewModels/MainViewModel.cs`.
- Cleaner: `CleanerEngine.cs`, `Modules/TempCleaner.cs`. GameDetection: `GameProfileRepository.cs`, `Discovery/GameDiscoveryEngine.cs`.
- Management: `DebloatManager.cs`, `ServiceManager.cs`, `StartupManager.cs`, `SecurityScanner.cs`. Optimization: `Optimizers/ProcessPriorityOptimizer.cs`, 새 `Optimizers/IProcessPriorityBackend.cs`.
- Tests: 기존 모든 test class에 IsolatedTest fixture 적용. SnapshotEngineTests, BoostEngineTests, BoostEngineFailureTests, StrictInvariantTests 및 기존 snapshot live/lifecycle 테스트 경로 수정. ProcessIdentityTests, CleanerSafety/SelectionTests, GameDiscoveryTests, DebloatClassifierTests, PreloadManagerTests, ServiceViewStaticResourceTests, WPF StartupXaml/LocalizationBinding/HotfixTests의 external dependency 격리.
- 새 test support: `IsolatedTest.cs`, `FakeProcessPriorityBackend.cs`, `FakeTestBackends.cs`, `SnapshotIsolationTests.cs`, `WindowsIntegrationFactAttribute.cs`.
- 문서: 기존 미커밋 `AGENTS.md`와 이 `Docs/TODO.md`. Publish/생성물/사용자 snapshot은 변경하지 않았다.

## 이전 세션 종료 체크포인트 — 2026-09-05 (격리 구현 전 기록)

### 재개 위치와 Git 상태

- **이 문서가 있는 worktree에서 이어서 작업한다:** `C:\Users\PC\Documents\Codex\2026-09-05\prior-conversation-with-codex-conversation-role\work\push-worktree`.
- branch: `codex/safe-git-workflow`; HEAD: `ab31d316e0c1aca7af732de8d1b668ce0e616b9f`.
- 체크포인트에서 `git fetch origin` 성공. upstream `origin/codex/safe-git-workflow`도 같은 HEAD이며 ahead/behind는 0/0. `origin/main`은 `cf72eadeac7a778313dd8b9be1d1828ab4f4b721`이다. 다음 세션 시작 시 다시 확인한다.
- `C:\Users\PC\Desktop\벨로체`는 별도 `main` worktree다. 대상 브랜치를 찾기 위해 그 checkout을 전환하거나 기존 파일을 덮어쓰지 않는다.
- 미커밋 파일은 `AGENTS.md`, `Docs/TODO.md` 두 개. 기존 `git add --intent-to-add` 상태이므로 `git diff`에 새 파일로 보이지만 실제 staged diff는 비어 있다. 이번 감사/체크포인트의 새 commit 및 push는 없다.

### 완료된 작업과 보존한 결정

- [x] 기존 Git workflow 수동 병합과 WPF startup/binding regression 보존 작업은 위 HEAD에 포함되어 있다.
- [x] `Scripts/git-watch-sync.ps1`은 Git write 없는 변경 감지만 수행한다. 자동 pull/stage/commit/push 방식으로 되돌리지 않는다.
- [x] `AGENTS.md`에 개발·검증·snapshot/restore·테스트 격리·Git 안전 규칙을 작성했다. 체크포인트에서는 이 파일을 수정하지 않았다.
- [x] 실제 소스/테스트 조사 결과를 아래 P1/P2/P3 항목에 근거와 완료 기준으로 기록했다. P0로 확정한 문제는 없다. 아래 문제의 제품 수정은 수행하지 않았다.
- [x] Publish 추적 상태를 조사했다. 대상 branch/origin main의 Publish 파일 21개는 여전히 tracked다. ignore 규칙만으로 기존 추적은 해제되지 않는다. 파일 삭제, untrack, history rewrite는 하지 않았다. 상세 내용은 P2-09를 따른다.
- 기존 보존 대상은 `Docs/DEVELOPMENT_SETUP.md`, `Scripts/git-watch-sync.ps1`, `Source/Veloce.App/Views/DashboardView.xaml`, `Source/Veloce.App/Views/SnapshotsView.xaml`, `Tests/Veloce.Tests/StartupXamlTests.cs`다. 이번 감사/체크포인트에서 이 파일들과 기존 제품 소스·테스트는 변경하지 않았다.

### 검증 상태와 미완료 작업

- [x] 같은 제품 소스 상태에서 `dotnet restore Veloce.sln` 성공, Release build 성공(오류 0 / 기존 경고 23).
- [x] test discovery 성공: 107개. **테스트 본문 실행 결과가 아니다.** 기존 Skip 선언 14개, 새 Skip 0개이며 assertion 약화나 예외 숨김 변경도 없다.
- [ ] `dotnet test Tests/Veloce.Tests -c Release --no-build` 전체 runtime 검증은 이번 감사에서 실행하지 않았다. 이전 세션의 93 pass / 14 Skip을 현재 검증 성공으로 대체하지 않는다.
- [ ] 기본 SnapshotEngine이 production LocalAppData를 사용하고 비-Skip 테스트 일부가 실제 Windows 설정을 변경한다. 안전한 격리 환경이 확보되지 않아 runtime 검증 및 commit/push gate가 미충족이다. Windows Sandbox 실행 파일도 확인되지 않았다.
- [ ] P1-01/P1-02의 저장소 주입·cleanup·fake Windows backend를 먼저 구현하거나, production 데이터/설정과 완전히 분리된 Windows 검증 환경을 확보해야 한다. 이번 체크포인트 요청에서는 제품 기능을 수정하지 않고 종료한다.
- [ ] 실제 Boost → 강제 종료 → 재시작 → Restore → 시스템 값 원복 검증(P1-07)은 별도 격리 환경의 manual validation이며 아직 실행하지 않았다.
- 검증 로그는 이 worktree의 ignored `TestResults/CodexAudit/restore.log`, `release-build.log`, `test-discovery.log`에 있다. 로그/생성물은 stage하지 않는다. 문서만 갱신한 체크포인트에서 build/test 성공을 새 실행 결과로 주장하지 않는다.

### 다음 세션의 첫 작업

1. 위 worktree의 `AGENTS.md`와 이 문서를 읽고 status/diff/cached/branch/upstream을 다시 확인한다. 미커밋 문서 및 사용자 변경을 보존한다.
2. P1-01/P1-02를 최우선으로 처리한다. SnapshotEngine 기본 생성자/static 경로와 `base.SaveSnapshot()` 테스트부터 추적하고, snapshot 외 config/profile/log 및 실제 optimizer 실행도 격리한다. 현재 상태에서 전체 runtime test를 바로 실행하지 않는다.
3. 안전성이 확보된 최종 소스에서 restore → Release build → 전체 runtime test를 실행한다. 새 Skip, 필터로 테스트 제외, assertion 약화로 통과시키지 않는다.
4. diff와 기존 변경 보존, 생성물/민감정보 제외를 확인한다. 모든 gate 충족 후에만 필요한 파일을 명시적으로 stage하고 Conventional Commit 및 현재 branch에 일반 push한다. push 직전에 다시 fetch한다.

## 감사 범위와 우선순위

Git 추적 목록을 기준으로 `Source/`, `Tests/`, `Scripts/`, `Installer/`의 C#, XAML, PowerShell, 프로젝트 파일 128개에 패턴 검색을 수행하고, 해당 실행 경로와 테스트를 읽었다. `Veloce.sln`, `.gitignore`, 개발 문서, Publish tree도 확인했다. 바이너리를 역공학하거나 모든 Windows 동작을 동적으로 검증한 감사는 아니다.

- **P0:** 즉각적인 배포 중단이 필요한 재현된 심각 사고. 이번 정적 감사에서 P0로 확정한 항목 없음. 안전성 보증을 의미하지 않는다.
- **P1:** 데이터 격리, 복원 불능, 잘못된 성공 표시, 사용자 재현 문제 등 우선 수정할 안전성·핵심 기능 문제.
- **P2:** 안정성, 자원 수명, 진단, 테스트 신뢰성, 개발환경 유지보수.
- **P3:** 버전·문서·불필요 코드·표기 정리.

검색 수치는 후보 수다. empty catch 51개에는 의도적인 cancellation 처리와 테스트도 포함된다. Task.Run 29개 중 반환/await하는 정상 호출도 있으며 모두 fire-and-forget이라고 분류하지 않았다. 명시적 `async void` 메서드는 2개지만 Action 기반 async command lambda도 별도로 조사했다.

## P1 — 우선 수정

### P1-01. Snapshot 테스트와 사용자 데이터 완전 분리 — 해결

현재 구현/검증은 상단 테스트 격리 절을 따른다. 아래 근거는 수정 전 감사 이력이다.

**확인 근거**

- `Source/Veloce.Core/Snapshot/SnapshotEngine.cs:13`: static readonly 저장 경로가 `Environment.GetFolderPath(LocalApplicationData) / Veloce / Snapshots`. 기본 생성자가 디렉터리를 만들며 저장 경로를 받는 overload/설정 주입이 없다.
- `SaveSnapshot`은 `{Id}.json.tmp`를 WriteThrough/Flush(true) 후 `{Id}.json`으로 이동한다. `GetSnapshot`, `GetAllSnapshots`, `DeleteSnapshot`도 같은 production 경로를 사용한다.
- 테스트에 `new SnapshotEngine()` 호출 11곳이 있다. Skip 테스트도 포함된 정적 호출 수이며 실제 저장 횟수와 다르다.
- 비-Skip `SnapshotEngineTests.CreateAndPersistSnapshot_SavesAndRetrievesAccurately`는 production에 저장·조회 후 정상 경로 끝에서 삭제한다. assertion/예외 발생 시 finally cleanup이 없다.
- 비-Skip `BoostEngineTests.ManualBoostAndRestore_ExecutesCleanly`는 실제 SnapshotEngine과 기본 optimizer를 사용하고 마지막에 DeleteSnapshot을 호출한다. 저장 실패 시 summary.Snapshot이 null일 수 있고 결과 검증도 부족하다.
- `BoostEngineFailureTests.cs:69`의 FailingSnapshotEngine은 성공 분기에서 `base.SaveSnapshot(snapshot)`을 호출한다. fake optimizer를 사용하더라도 snapshot persistence는 실제 production 쓰기다.
- BoostEngineFailureTests의 IDisposable cleanup은 존재한다. 다만 `TrackSnapshot`이 Boost 완료 후 호출되므로 그 전에 실패하거나 프로세스가 종료되면 누락될 수 있다. cleanup 자체도 기본 production 엔진을 생성한다.
- StrictInvariantTests의 MockSnapshotEngine은 Save를 override하여 메모리로 처리하지만 base 생성자의 production 디렉터리 생성 부작용은 남는다.
- Lifecycle/CrashRecovery/PowerPlan/Restore 테스트에도 production 엔진과 정상 종료 지점 cleanup이 있다. Roblox 테스트는 finally가 있으나 production 공유를 해결하지 않는다.
- `Tests/Veloce.Tests/AssemblyInfo.cs:4`는 assembly 병렬 실행을 끈다. GUID ID와 process-local FileLock은 존재하지만 별도 dotnet test 프로세스·다른 worktree·실행 중인 Veloce 사이의 공유 저장소 문제를 막지 못한다.

**영향:** 사용자가 보고한 `TestGame`, `LifecycleIntegrationTestGame`, `test.exe` 잔여 데이터와 부합하는 쓰기 경로가 존재한다. 이번 감사에서는 사용자 snapshot 내용이나 과거 잔여 파일의 출처를 다시 판정하지 않았다.

**완료 기준**

- [ ] storage root를 생성자/저장소 인터페이스로 주입하고 production 기본값과 테스트 root를 명확히 분리한다.
- [ ] 기본 생성자, base.SaveSnapshot, fake, 모든 integration fixture를 검사해 테스트 전용 임시 경로로 전환한다.
- [ ] 생성 직후 경로/ID를 기록하고 finally/IDisposable/IAsyncLifetime cleanup을 구현한다. 실패·프로세스 중단 잔여물의 안전한 정리 정책도 테스트 소유 root에 한정한다.
- [ ] production 경로 접근이 발생하면 실패하는 regression, 병렬 프로세스/여러 worktree 격리, 저장 실패·손상 파일·cleanup 실패 테스트를 추가한다.
- [ ] ConfigurationManager, GameProfileRepository, LocalizationManager, Logger도 격리한다. 프로필 추가/삭제, 언어 전환 및 MainViewModel 생성 테스트가 사용자 config/games/logs를 공유한다.

### P1-02. 비-Skip 테스트의 실제 시스템 변경 차단 — 기본 suite 해결

현재 fake/opt-in 구분은 상단 테스트 격리 절을 따른다. 실제 Windows VM 검증은 미완료다. 아래는 수정 전 감사 이력이다.

`BoostEngineTests.cs:33`은 Safe profile로 실제 기본 BoostEngine을 호출한다. Safe라는 이름과 달리 PowerPlanOptimizer는 profile을 보고 변경을 막지 않으며 GameMode/Registry/CoreParking도 실제 native/Registry API를 호출한다. production snapshot 저장이 성공하면 실제 변경에 도달할 수 있다. `ProcessIdentityTests.Restore_SameProcessIdentity_Restores`도 실제 testhost priority를 복원하며 이전 priority를 따로 보존하지 않는다.

기존 14개 Skip이 모든 시스템 변경 테스트를 포괄하지 않는다. PowerPlan, Roblox, Command, CrashRecovery 등의 Skip을 임의로 해제하거나 추가 Skip으로 위 문제를 숨기지 않는다.

- [ ] Windows API/Registry/process backend를 주입하고 일반 suite에서 실제 mutation을 금지한다.
- [ ] 실행 전 테스트 storage와 backend가 격리되었는지 검증하는 명시적 guard를 도입한다.
- [ ] 실제 시스템 검증은 복구 가능한 전용 Windows VM/테스트 장비에서 수행하고 unit test와 결과를 분리한다.
- [ ] 테스트 결과의 시스템 원복 여부를 실제 baseline과 비교한다. 사용자 PC에서 먼저 실행한 뒤 잔여물만 삭제하는 방식은 사용하지 않는다.

### P1-03. BeforeValue의 durable 저장과 수동 optimizer 우회 경로 — transaction 핵심 해결

`BoostEngine.cs:80`은 mutation 전에 초기 snapshot 저장 실패를 검사한다. 하지만 처음에는 Items가 비어 있고 `ApplyAsync` 호출(:144) **후** 항목을 저장(:153)한다. PowerPlan/GameMode/Registry/CoreParking/TimerResolution 등의 optimizer는 변경 뒤 SnapshotItem을 추가한다. 따라서 변경과 다음 저장 사이의 crash에서 해당 BeforeValue를 잃을 수 있다.

`MainViewModel.ApplySingleOptimizerAsync`(:1286)는 CreateSnapshot → ApplyAsync → SaveSnapshot 순서이며 최초 persistence guard도 없고 Save 반환값도 무시한다. RestoreSingleOptimizerAsync는 restore 결과·snapshot 상태 저장 없이 복원 로그를 남긴다.

- [x] prepare/query → BeforeValue와 대상 identity 기록 → durable save → mutation → 실제값 검증 → 결과 저장의 공통 transaction API를 사용한다.
- [x] 자동 Boost와 수동 단일 Apply/Restore가 같은 transaction 경로를 사용한다.
- [x] mutation 전 durable record, post-mutation 저장 실패, rollback 저장 실패와 crash용 intent reload를 fault injection으로 검증한다. 실제 프로세스 crash는 P1-07에서 검증한다.
- [x] 초기·중간·최종·rollback 저장 실패를 summary와 수동 UI에 전파한다.
- [x] 자동 game lifecycle summary/restore 실패 전파는 최신 P1-06 구현으로 해결했다.

### P1-04. 부분 변경, restore 순서, Registry baseline 손실 — 현재 production 1회 실행 경로 해결

- BoostEngine restore는 optimizer 목록을 역순으로 순회한다(:212). 실제 mutation journal의 항목 역순은 아니다. 각 optimizer는 주로 첫 SnapshotItem을 찾아 반복 실행/중복 항목을 충분히 표현하지 못한다.
- CoreParkingOptimizer는 PowerWriteACValueIndex 성공 뒤 PowerSetActiveScheme 또는 재조회 실패 시 SnapshotItem 추가 전에 반환한다. 이미 변경한 값을 rollback에서 찾지 못할 수 있다.
- PowerPlanOptimizer는 변경 호출 성공과 재조회 검증 성공을 합친 `success`로 IsMutated/IsRestorable을 설정한다. 변경했지만 검증 실패한 경우 복원 대상이 누락될 수 있다.
- GameModeOptimizer는 값 부재를 1, RegistryOptimizer는 SystemResponsiveness 부재를 20으로 읽고 restore 시 DWORD를 쓴다. 원래 값 부재·RegistryValueKind를 보존하지 않는다. 일부 검증 실패를 Skipped로 보고한다.
- TimerResolutionOptimizer는 NtQueryTimerResolution의 반환 성공을 확인하지 않고 mutation한다. restore가 특정 timer 요청을 revoke하는 구현은 존재하며 전역 15.6ms 강제 설정으로 되돌리면 안 된다.

- [x] 실제 변경과 검증 성공을 분리하고 부분 변경과 불명확한 예외 경로를 복원 대상으로 남긴다.
- [x] 현재 Registry/GameMode 대상의 value 존재 여부, hive/path 계약, kind와 원본 값을 보존하며 원래 값이 없으면 삭제로 복원한다.
- [x] 실패/Unsupported/Skipped를 구분하고 rollback 실패 또는 복구 optimizer 누락 시 RecoveryRequired가 유지되는지 테스트한다.
- [x] resource identity 기반 최신 active snapshot arbitration과 item-level restore contract를 추가했다. 계약 없는 중복 item은 mutation 없이 `IncompleteMutationJournal`로 차단한다. production optimizer는 현재 각각 하나의 target만 기록하며, 새 multi-target optimizer는 `IItemRestoreOptimizer`를 구현해야 한다.

### P1-05. Single-instance 기존 창 복원

사용자 재현: 프로세스는 살아 있으나 창이 보이지 않을 때 재실행하면 두 번째 프로세스만 종료된다.

**현재 상태 (2026-09-05):** `SingleInstanceMutex`는 실제 이름과 일치하는 `Local\Veloce_Gaming_System_Optimizer_Mutex`를 사용해 현재 Windows session만 소유한다. Mutex를 만들지 못하면 중복 창을 허용하지 않고 startup을 중단한다. 첫 인스턴스는 창 생성 전에 `PipeOptions.CurrentUserOnly` Named Pipe listener를 시작한다. 이름에는 현재 session ID가 포함되어 다른 session과 통신하지 않는다. 두 번째 인스턴스는 `ActivateMainWindow` 단일 메시지만 최대 3초 동안 전달한 뒤 종료한다. 알 수 없는 메시지는 기록하고 무시한다.

listener 요청은 WPF Dispatcher에서 처리한다. 창이 아직 만들어지지 않았으면 activation을 보류했다가 attach 직후 적용하고, hidden 창은 `Show()`, minimized 창은 `WindowState.Normal`, 이후 `Activate()`, 일시적 Topmost toggle 및 `SetForegroundWindow`를 수행한다.

`App.OnExit`는 listener completion을 기다리지 않고 `RequestStop()`으로 cancellation을 signal한 뒤 active pipe를 dispose한다. listener는 activation callback의 Task를 관찰해 예외를 기록하지만 완료를 await하지 않는다. 따라서 callback이 Dispatcher에 queued된 상태에서도 UI Dispatcher와 listener 사이에 상호 대기가 없다. callback에는 cancellation token을 전달하고 Dispatcher action 직전에도 취소/종료를 확인한다. listener state는 NotStarted/Running/Stopping/Stopped로 idempotent Start/Stop/Dispose를 처리한다.

- [x] 동일 사용자/세션 mutex 이름과 failure 정책을 일치시켰다.
- [x] 제한된 Named Pipe activation IPC와 malformed message 무시를 구현했다.
- [x] startup race, hidden/minimized 창 복원, WaitForConnection/read 중 stop, delayed Dispatcher 유사 callback 중 stop, repeated Stop/Dispose, 종료 뒤 request, 다수 secondary request를 timeout 회귀 테스트로 검증했다.
- [ ] 실제 Windows foreground 정책은 다른 foreground process가 강하게 잠근 경우 `SetForegroundWindow`가 거부할 수 있다. temporary Topmost fallback 뒤에도 OS가 포커스를 거부하는 실제 사용자 조건은 disposable desktop 환경에서 계속 확인한다.
- [ ] `--minimized` startup에는 여전히 실제 tray icon 구현이 없다. 별도 UX 결정과 함께 구현 여부를 정한다.
- [x] safe mode standalone smoke test에서 visible 창과 startup 시 hidden 창을 각각 재실행했다. 이후 3 cycle에서 primary → secondary activation → primary 종료 직전 secondary launch → 재실행을 반복했다. secondary는 정상 종료했고 각 cycle 뒤 Veloce process는 0개였다. Boost와 Windows optimizer는 실행하지 않았다.
- [ ] 실제 tray, 동시 startup, elevated/non-elevated, stale IPC, 비정상 종료 후 재실행은 별도 disposable desktop 환경에서 검증한다.
- [ ] 두 번째 프로세스 통지 실패와 crash path의 진단/handle 정리를 process-level로 추가 검증한다.

### P1-06. Crash Recovery 상태 판정과 UI 성공 표시

**현재:** 아래는 최초 감사 근거다. 최신 상태/owner/reason/UI 구현은 문서 상단을 따른다. 실제 VM 검증은 P1-07에 남는다.

`SnapshotEngine.GetActiveUnrestoredSnapshots`(:176)는 `IsActive && !IsRestored`만 검사한다. `CrashRecoveryEngine.HasUnfinishedSessions`는 이를 이전 실행의 unfinished session으로 로그하며, MainViewModel 초기화(:550)는 하나라도 있으면 RecoveryRequired 상태로 전환한다. session owner/process lifetime/schema/recovery reason을 사용하지 않는다.

SnapshotRecord는 GameName, ProcessName, CreatedAt, IsActive, IsRestored, RecoveryRequired, IsPersisted를 가진다. BoostSummary에는 PersistenceFailed가 있고 BoostEngine의 rollback/저장 실패 처리도 일부 존재한다. 그러나 정상 active session, 이전 unrestored session, 실제 crash, rollback failure, persistence failure가 조회 모델에서 구분되지 않는다. `BoostEngineFailureTests.TestD`는 메모리의 RecoveryRequired=true가 저장 실패 때문에 디스크에는 false로 남는 경우를 이미 검증한다.

`CrashRecoveryEngine.DismissSnapshot`은 IsActive=false 뒤 Save 반환값을 검사하지 않고 dismissed 로그를 남긴다. `MainViewModel.OnGameStarted`, ExecuteBoostForProfileAsync는 summary 실패 상태를 검사하지 않고 BoostActive로 전환하며, OnGameExited는 restore bool을 무시하고 Restored/Idle로 전환한다.

SnapshotsView에는 GameName·CreatedAt·항목 값·restore 버튼이 이미 있다. ProcessName·RecoveryRequired·recovery reason 표시와 복원 실패에 맞는 action 상태는 부족하다.

- [x] 상태 및 reason, owner session/process identity, 마지막 persistence 결과를 모델링하고 정상 live session을 crash로 판정하지 않게 한다.
- [x] disk/memory 불일치 시 안전하게 안내하고 실패를 성공 배너/로그로 덮지 않는다.
- [x] 기존 GameName/CreatedAt/restore action을 보존하고 ProcessName, RecoveryRequired, reason, 복원 가능 여부/실패 이유를 추가한다.
- [ ] unresolved snapshot dismiss는 거부하고 저장 반환값을 확인하도록 했지만, 향후 dismiss UI를 추가한다면 사용자 확인·감사 로그 정책을 별도로 정의한다. IsActive=false만으로 미복원 위험을 숨기지 않는다.

### P1-07. 실제 Crash / Restart Recovery 수동 검증 — 미실행 release gate

unit test와 별개로, 복구 가능한 전용 Windows VM/테스트 장비에서 아래를 수행한다. 이번 문서 감사에서는 실행하지 않았다.

1. Veloce 실행.
2. 격리된 테스트 프로세스로 Boost 수행.
3. 실제 시스템 설정 변경과 durable snapshot의 BeforeValue 확인.
4. Veloce 프로세스 강제 종료.
5. Veloce 재실행.
6. 해당 unrestored/recovery session과 reason 감지 확인.
7. Restore 실행.
8. 시스템 상태가 실제 baseline으로 원복되었는지 확인.

표준 사용자/관리자, framework-dependent/single-file에서 각각 기록한다. 초기·중간·최종 저장 실패, partial mutation, rollback failure, 강제 종료 타이밍도 포함한다. 실패 시 RecoveryRequired와 증거가 남아야 한다. 실행 일시·빌드 hash·Before/After·결과를 별도로 보관한다.

### P1-08. optimizer 활성화 정책 불일치

`BoostEngine`의 registry 설정 분기는 `RegistryGamingTweaks`를 비교하지만 실제 RegistryOptimizer.Id는 `Registry`다. 따라서 `EnableRegistryOptimization=false`가 해당 optimizer를 건너뛰게 하지 못한다. Memory 관련 분기는 `MemoryWorkingSet`인데 클래스 Id는 `Memory`이며 현재 등록 목록에는 없다. Safe profile 이름만으로 Registry 등의 동작이 차단된다고 판단할 수 없다.

**현재 변경:** 이번 transaction 수정에서 비교 ID를 실제 `Registry`와 `Memory`로 맞췄다. Memory는 여전히 production 등록 목록에 없고 비가역이라 transactional 실행도 Unsupported다. ID 상수화와 설정별 Apply 0회 regression은 아직 남아 있다.

- [ ] ID를 한 곳에서 정의하고 설정 비활성화 시 Query/Apply/mutation 호출 여부를 fake backend로 검증한다.
- [ ] profile/risk/사용자 설정 우선순위를 명시하고 표시되는 옵션과 실행 경로를 일치시킨다.
- [ ] 현재 등록 optimizer 6개는 고유 ID다. 중복 등록이 확인된 것은 아니며, future duplicate guard를 추가한다.

## P2 — 신뢰성 및 유지보수

### P2-01. snapshot schema, migration, 파일 경로 방어

SnapshotRecord에 SchemaVersion이 없다. `SnapshotEngine.MigrateLegacySnapshot`은 ProcessPriority의 TargetProcessId 누락만 검사하며, 같은 조건에서 isLegacy=true와 isSafeToMigrate=false를 함께 설정한다. 현재 코드에서는 isLegacy 분기 안의 안전 migration 저장 경로가 도달 불가능하다. 타입 없는 legacy BeforeValue, forward version, 손상 JSON 및 orphan .tmp는 체계적인 migration/quarantine 모델이 없다. Get/Save/Delete에서 ID를 파일명에 결합하지만 canonical root containment 검증은 없다. 현재 외부 입력으로 악용 가능한지까지 확인한 것은 아니다.

- [ ] versioned schema와 단계별 migration, forward-version 거부, immutable 원본 보존 및 손상 파일 격리 도입.
- [ ] path traversal/absolute ID 거부, 프로세스 간 저장 충돌 및 atomic replace 회복 검증.
- [x] legacy process identity 부족을 임의 PID 복원으로 우회하지 않고 LegacyUnknown/IncompleteMutationJournal reason을 보존한다. 전체 schema 검증은 위 미완료 항목이다.

### P2-02. async lifecycle, cancellation, IDisposable 소유권

현재 Boost/Restore 경로는 Task + VM gate로 직렬화하고 실패를 전파한다. P1-05 listener의 UI Dispatcher 상호 대기는 non-blocking cancellation으로 해소했지만, 아래 최초 감사의 background task 전체 수명·취소·dispose 문제는 여전히 남아 있다.

MainViewModel의 OnGameStarted/OnGameExited는 async void이며 catch는 있지만 동시에 실행되는 start/exit의 순서·취소를 통제하지 않는다. RelayCommand는 Action을 받으므로 async lambda도 await 가능한 command 계약이 아니다. 초기화(:505), preload(:577), 저장 알림(:1438)의 Task.Run을 추적하지 않는다.

MainViewModel/SubsystemContainer는 IDisposable 계약이 없고 생성한 HardwareMonitorEngine/GameDetectionEngine의 Dispose를 App.OnExit가 호출하는 경로를 찾지 못했다. 두 engine 자체에는 Dispose가 있다. 익명 이벤트 구독과 singleton preload가 수명을 더 길게 유지할 수 있다.

- [ ] Task 기반 lifecycle coordinator/async command, 재진입 방지, 취소·오류 전파·종료 대기를 설계한다.
- [ ] event unsubscribe와 cancel → await → dispose를 구현하고 초기화 중 창 종료/게임 종료를 테스트한다.
- [ ] HardwareMonitorEngine의 background GPU 초기화 task와 timer callback의 종료 경쟁을 점검한다.

### P2-03. preload semaphore 및 성공 상태

`BackgroundPreloadManager.ExecuteBoundedTaskAsync`는 WaitAsync가 취소되어 획득하지 못한 경우에도 finally에서 Release한다. PreloadGamesAsync는 일반 예외 시 ErrorMessage를 설정하면서 Status=Ready를 설정한다. StartPreloadAsync는 이전 CTS를 cancel하지만 교체 전 dispose/이전 실행 완료 대기가 없고 Dispose가 작업 진행 중 semaphore를 정리할 수 있다.

- [ ] 획득 여부를 추적하고 취소/재시작/Dispose 중 release 불균형을 재현하는 테스트 추가.
- [ ] Ready/Failed/Stale 의미와 completed count를 구분하고 작업 종료 이후 리소스 해제.

### P2-04. Process / Registry / PowerShell 리소스와 timeout

- ProcessPriorityOptimizer.RestoreAsync의 Process.GetProcessById(:142) 결과는 using/Dispose가 없다. native hProc는 finally로 닫는다.
- SecurityScanner.ScanModulesAsync의 Process.GetProcesses 결과와 MemoryOptimizer 순회 Process wrapper의 Dispose가 누락되어 있다. GameDetectionEngine은 비활성 Process들을 finally에서 Dispose하는 정상 경로가 존재한다.
- DebloatManager, BcdQueryOptimizer, PowerPlanOptimizer는 Process를 using하지만 ReadToEnd 후 WaitForExit를 호출하여 timeout이 read hang을 제한하지 못한다. Debloat의 timed wait 결과·ExitCode·stderr 검사와 timeout 후 자식 종료가 부족하다. Dispose 자체가 프로세스를 종료시키지는 않는다.
- RegistryKey는 주요 optimizer/scanner/StartupManager에서 using으로 관리된다. 이번 검사에서 특정 RegistryKey 누수를 확정하지 않았으므로 모든 Registry 호출을 누수라고 분류하지 않는다.

- [ ] async stdout/stderr 동시 수집, timeout/cancellation, ExitCode, null start, kill-tree 후 await, Dispose를 공통 실행기로 관리.
- [ ] Process wrapper·ServiceController·WMI collection 수명을 검증하고 반복 scan 후 handle 증가를 계측.
- [ ] PowerShell 문자열에 package 이름을 직접 삽입하는 경로는 매개변수 전달과 escaping을 점검. 현재 외부 공격 입력 경로가 입증된 것은 아니다.

### P2-05. empty/broad catch와 logging 실패

empty catch 검색 51개를 일괄 제거하지 말고 예상 access-denied/cancellation과 비정상 failure를 분리한다. 대표 위치는 ViewModelBase.OnPropertyChanged, app startup/crash 로그 저장, scanner별 parse, optimizer query fallback이다. 조회 실패가 기본값/Unknown으로 바뀌어 mutation 전제 조건을 만족한 것처럼 보이지 않게 한다.

Logger는 로그마다 fire-and-forget Task.Run으로 파일에 기록하고 쓰기 실패를 무시한다. 선언된 PendingLogs는 사용하지 않으며 shutdown flush가 없다. RecentLogs ObservableCollection을 여러 호출 스레드에서 갱신할 수 있고 event subscriber 예외도 별도 경계가 없다.

- [ ] bounded queue와 단일 writer, 종료 flush, 디스크 실패 fallback, thread-safe UI 전달을 도입한다.
- [ ] 실패 결과에 대상·단계·오류 코드를 남기고 실패를 정상 default/Ready로 변환하지 않는다.

### P2-06. WPF binding, UI blocking, startup regression 신뢰성

기존 Dashboard/Snapshots OneWay 수정은 보존한다. 현재 XAML의 명시적 TwoWay는 Cleaner IsSelected(setter 있음), ComboBox 템플릿 IsDropDownOpen으로 확인되며 이 두 건을 getter-only 버그로 분류하지 않는다. implicit binding mode까지 완전히 안전하다고 보증한 것은 아니다.

StartupXamlTests.RunInSta는 Thread.Join(5000) 반환 bool을 검사하지 않아 thread가 미완료여도 통과할 수 있다. LocalizationBindingTests도 Join(8000) 결과를 검사하지 않고 일부 view 생성 예외를 무시한다. MainViewModel을 생성하는 테스트가 background subsystem과 전역 localization/Dispatcher 상태를 공유한다. 이전 작업의 원격 기준 suite hang도 이 영역의 추가 진단 필요성을 보여주지만 근본 원인이 확정된 것은 아니다.

App.DispatcherUnhandledException은 모든 예외에 Handled=true를 설정한다. ViewModelBase.RunOnUI는 동기 Dispatcher.Invoke를 사용하고 일부 optimizer/PowerShell 조회도 동기 대기다. 살아 있으나 응답하지 않는 UI와 테스트 false pass 위험을 구분해 조사해야 한다.

- [ ] STA thread 완료·binding trace·예외를 확실히 검증하고 test-owned Dispatcher/engine 수명을 관리한다.
- [ ] 실제 startup/hidden/minimized/언어·theme 전환 regression을 보강한다. assertion 약화·예외 무시를 추가하지 않는다.
- [ ] UI thread의 disk/native/process 작업을 비동기 경계로 이동하고 치명적 오류의 shutdown/recovery 정책을 정의한다.

### P2-07. management 변경의 복원·검증 계약

StartupManager는 run Registry 값을 다른 key로 옮기고 startup 파일은 File.Move(..., true)로 이동한다. Registry kind/hive 보존, 동일 이름 충돌, 실패 중간 상태의 복구가 충분한지 추가 검증이 필요하다. ServiceManager의 서비스 상태 변경과 DebloatManager의 패키지 제거는 Boost snapshot transaction을 사용하지 않는다. 제거/cleaner 작업이 자동으로 복원 가능하다고 표현되지 않도록 구분해야 한다.

TempCleaner.CleanAsync는 temp 하위 디렉터리를 재귀 삭제하고 예외를 무시한다. source/사용자 data의 임의 삭제를 실행해 검증하지 않는다.

- [ ] 관리 작업별 baseline/명시적 사용자 action/검증/복구 가능한 범위를 정의한다.
- [ ] 파일 이동 충돌·Registry type 보존·partial failure·reparse point/allowed-root containment를 fake filesystem/registry로 검증한다.

### P2-08. single-file publish와 권한 상승

App startup은 Process.GetCurrentProcess().MainModule.FileName 뒤 Assembly.Location fallback을 사용한다. MainViewModel.DeploymentDisplay는 Veloce.dll 존재 여부로 배포 형태를 추정한다. 현재 csproj는 net8.0-windows/WPF, Version 1.0.9이며 single-file 설정은 문서의 publish 명령으로 전달한다.

현재 Source에서 runas 재실행 경로와 명시적 관리자 manifest를 찾지 못했다. Registry HKLM/일부 native 변경은 권한 부족으로 실패할 수 있다. Installer PowerShell의 관리자 검사는 앱 내부 권한 흐름을 대신하지 않는다.

- [ ] framework-dependent/single-file 각각 리소스·native dependency·실행 경로·작업 디렉터리·진단 버전을 실제 패키지로 확인한다.
- [ ] 관리자 권한 필요 작업의 사전 안내, 취소, IPC/단일 인스턴스 상호작용과 안전한 오류 전파를 설계한다. 검증을 위해 사용자 PC에서 임의 승격 mutation을 실행하지 않는다.

### P2-09. Publish 추적 해제 계획 — 이번 작업에서 삭제하지 않음

감사 기준 브랜치와 origin/main은 `Publish/win-x64/` **21개 파일**을 추적한다: DLL 10개, PDB 8개, EXE 1개, JSON 2개. runtimeconfig와 deps JSON이 있고 EXE 크기는 152,064바이트로 framework-dependent apphost 형태다. 현재 작업 브랜치에서 `Publish/single-file/` 추적 파일은 없다.

`.gitignore`에 `[Pp]ublish/` 및 `Publish/`가 있고 `git check-ignore --no-index`에서도 일치한다. 이미 tracked인 21개 파일은 ignore 추가만으로 추적이 해제되지 않는다. 별도 로컬 main에는 과거 single-file 실행 파일과 PDB가 더 있으며, 이번 브랜치의 21개와 혼동하지 않는다. 이전 작업에서 확인한 로컬 두 EXE는 각각 162,541,070바이트다.

- [ ] `git ls-files -- Publish/`로 대상을 다시 검토하고 배포물만 들어 있는지 확인한다.
- [ ] 필요할 때 별도 검토된 커밋에서 `git rm --cached -r -- Publish/`로 **index에서만** 제거한다. 이 명령은 이번 감사에서 실행하지 않았다. 실제 파일 보존을 전후 확인하고 staged diff가 Publish에만 한정되는지 검토한다.
- [ ] 산출물은 release/CI artifact로 배포한다. 기존 Git history는 rewrite하지 않는다. 현재 tree에서 추적을 해제해도 과거 대용량 blob은 history에 남는다는 한계를 명시한다.

## P3 — 정리

### P3-01. 사용자 경로, 문서·버전 표기

HotfixTests.cs:45/126/154에 특정 사용자 Desktop 경로 fallback 세 곳이 있다. 다른 worktree를 테스트하면서 해당 PC 원본 source를 읽어 잘못 통과할 가능성이 있으므로 명시적 test content root로 전환한다. 문서·installer에도 환경별 예시/배포 경로가 있으므로 실행 코드의 하드코딩과 구분한다.

csproj는 1.0.9, MainViewModel.VersionDisplay도 v1.0.9, App startup fallback은 1.0.3, README 개요는 v1.0.2다. assembly metadata를 표시 기준으로 통일하고 문서의 역사적 기록은 현재 사양과 구분한다.

### P3-02. dead code·이름·encoding

MemoryOptimizer는 현재 BoostEngine에 등록되지 않았고 실제 working set trimming은 신뢰할 수 있게 복원할 수 없다. snapshot item 추가 없이 변경하는 구현이므로 단순히 등록해 활성화하지 않는다. MemoryWorkingSet/Memory ID 불일치, 미사용 Logger.PendingLogs, 미사용 Global MutexName 상수, 연결되지 않은 MainWindow.MergedDictionaries_CollectionChanged handler를 정리 후보로 기록한다. 생성 코드/리플렉션 여부 확인 없이 삭제하지 않는다.

BoostEngineFailureTests.cs에는 UTF-8로 해석되지 않는 주석 바이트가 확인되었다. assertion/동작을 보존하며 인코딩과 깨진 주석을 별도 정리한다.

### P3-03. 명시적 기술부채 표식과 obsolete API

감사한 코드/테스트/스크립트에서 TODO/FIXME/HACK 및 `[Obsolete]`, SYSLIB, BinaryFormatter, Thread.Abort, WebClient 표식 검색 결과는 0건이다. 표식 부재는 문제가 없다는 뜻이 아니며 위 실제 실행 경로를 근거로 TODO를 작성했다. API 전체의 최신 지원 여부를 검증한 결과도 아니다. 향후 빌드 analyzer 결과로 deprecated API와 사용하지 않는 필드를 분류한다. `.gitignore`의 중복 Publish/TestResults 규칙과 기존 끝 공백은 제품 문제와 분리해 정리한다.

## 다음 개발 작업 TOP 5

1. P2-01: versioned schema, legacy/손상/future record 검증, quarantine, atomic write 회복 및 파일 경로 방어.
2. P1-07: 별도 disposable Windows VM에서 실제 Boost → crash → restart → restore 검증.
3. P2-02: background task 종료 대기·취소·dispose와 lifecycle race 처리.
4. P2-04: Process/PowerShell timeout, cancellation, handle lifetime 정리.
5. P2-03: preload semaphore 및 cancellation 상태 일관성.

## 최초 문서 감사의 검증 기록 (격리 구현 전 기록)

문서 작성 전 기준 Skip 선언은 14개이며 새 Skip은 0개다. 기존 source/테스트/workflow는 변경하지 않았다. 이번 감사에서 수행한 검증은 다음과 같다.

| 명령/검증 | 결과 |
| --- | --- |
| `dotnet restore Veloce.sln` | 성공, exit 0 |
| `dotnet build Veloce.sln -c Release --no-restore` | 성공, exit 0, 오류 0, 기존 코드 경고 23 |
| `dotnet test Tests/Veloce.Tests -c Release --no-build --list-tests` | discovery 성공, 107개 발견; 테스트 본문 실행 아님 |
| 요청한 전체 runtime test 명령 | 아래 production 격리 결함 때문에 실행 보류; 현재 성공 결과 없음 |
| `git diff --check`, 문서 diff/상태 및 보존 대상 검사 | 문서 내용과 기존 변경 보존 검토; runtime 성공을 대체하지 않음 |

이전 작업에서의 93 pass / 14 Skip을 이번 작업의 실행 결과로 재사용하지 않는다. 전체 runtime test 성공 전에는 이번 문서도 commit/push하지 않는다. 문서 두 파일을 미커밋 상태로 보존하여 P1-01/P1-02 해결 또는 격리된 Windows 테스트 환경 확보 후 검증을 이어갈 수 있게 한다.

**전체 runtime suite의 안전 전제 조건:** 현재 default SnapshotEngine 및 비-Skip 실제 optimizer 테스트 때문에 production LocalAppData/Windows 설정과 분리된 실행 환경이 필요하다. 일반 shell sandbox가 별도 사용자 이름을 사용해도 `Environment.GetFolderPath(LocalApplicationData)`가 사용자 production 경로를 반환하는 것을 확인했으며, 이것을 데이터 격리로 간주하지 않는다. Windows Sandbox 실행 파일은 현재 설치된 경로에서 확인되지 않았다. 안전한 실행 환경이 확보되지 않으면 전체 테스트 성공 및 commit/push gate는 미충족으로 보고한다. 이 문서 작성을 이유로 테스트를 임의로 Skip하지 않는다.
