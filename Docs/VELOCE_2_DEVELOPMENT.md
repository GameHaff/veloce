# Veloce 2.0 개발 현황

통합 개발 브랜치는 `development/veloce-2.0`이다. UI와 게임 세션 개선을 포함한 `2fc6b97` 위에 .NET 10 전환 커밋 `1d6bd74`가 있으므로 별도 병합은 필요하지 않았다. 기존 C#과 WPF를 사용한다. C++ 코드는 Windows 러너에서 Direct3D 프레임을 생성하는 테스트에만 사용한다.

| 단계 | 구현 범위 | 남은 검증과 기능 |
|---|---|---|
| P0 | 전원 계획, 레지스트리, 코어 파킹, 프로세스 우선순위, 타이머 변경을 사전 기록한다. 사용자 설정을 모든 프로필에서 존중하며 외부 변경은 자동으로 덮어쓰지 않는다. | 전원 강제 차단과 모든 API 실패 지점에 대한 실환경 검증이 남아 있다. |
| P1 | PresentMon CLI로 표시 프레임을 수집하고 FPS, Low, 백분위수, 긴 프레임 시점, 프레임타임 그래프 및 JSON 내보내기를 제공한다. GPU 사용률을 물리 엔진과 어댑터별로 계산한다. | GPU 작업 시간과 표시 간격으로 긴 프레임의 원인 후보를 제시하고, 캡처를 세션별로 보관한다. DXGI에서 전용 VRAM을 읽는다. 전체 센서 통합과 조건을 통제한 최적화 전후 비교가 남아 있다. |
| P2 | Win32 프로세스 스냅샷으로 알려진 게임만 연다. 동시 세션을 추적하며 자동 복원은 마지막 게임이 종료될 때 실행한다. GOG 레지스트리 설치 기록과 Roblox Player를 검색하고, Roblox 버전 변경 후에도 프로필 설정을 보존한다. | 공유 설정을 여러 정책으로 조합하는 기능, 동적 정책, 새 플랫폼 스캐너가 남아 있다. |
| P3 | 예약 작업을 조회하고, Microsoft 경로를 보호하며, 변경 전 정의를 저장한 뒤 사용 상태를 바꾼다. 정의가 바뀌었으면 복원을 중단한다. | 제조사별 GPU 설정과 추가 시스템 관리 기능이 남아 있다. |
| P4 | 하드웨어 콜백 겹침을 방지한다. 단일 프로세서 그룹에서 CPU 카운터를 Win32 시간 차분으로 읽는다. GPU 카운터를 게임 실행 시 1초, 유휴 상태에서 5초 간격으로 읽으며 Windows 프로세스 측정 스크립트를 제공한다. | 장시간, 트레이, 실제 게임 중 오버헤드와 GC 측정이 남아 있다. |
| P5 | 기존 메뉴, 스타일, 한국어·영어에 성능, 예약 작업과 복구 오류 표시를 연결한다. | 여러 테마와 해상도의 수동 상호작용 검증이 남아 있다. |

## FPS 계산과 의존성

PresentMon 2.6.0 Windows x64 공식 콘솔 실행 파일은 성능 화면에서 사용자가 선택한다. ETW 캡처에 필요한 Windows 권한은 PC 환경에 따라 다르다. PresentMon의 MIT 라이선스를 적용하며 현재 배포에는 해당 실행 파일을 포함하지 않는다. OptimizerDuck의 공개 문서에서 예약 작업 탐색과 항목별 복구 방식을 참고했다. 이 프로젝트는 GPLv3를 명시하며 소스 코드는 사용하지 않았다. Veloce의 세션별 프레임 기록은 해당 프로젝트의 설정 변경 중심 기능에 추가되는 측정 방식이다. [OptimizerDuck 문서](https://github.com/itsfatduck/optimizerDuck#readme) [PresentMon 콘솔 문서](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md)

캡처 대상 PID와 표본이 가장 많은 하나의 스왑 체인에서 드롭되지 않은 표시 프레임 간격을 사용한다. 평균 FPS는 `1000 / 평균 간격(ms)`이다. 1%와 0.1% Low는 각각 가장 느린 해당 구간의 평균 간격에 같은 식을 적용하며 최소 표본은 100프레임과 1,000프레임이다. P95, P99, P99.9는 최근접 순위이며 긴 프레임은 `max(33.333 ms, 중앙값 × 2)`를 넘는 표본이다. 같은 게임의 직전 캡처와 비교할 때 게임 장면과 옵션이 통제되지 않았음을 표시한다.

## 기존 17개 미실행 테스트 확인

| 기존 테스트 | 원인과 처리 |
|---|---|
| `InstalledLaunchersDiscoverGamesAndIgnoreMissingExecutables` | 기본 작업의 옵트인 제한. 설치된 Steam·Epic 클라이언트와 테스트 매니페스트를 쓰는 Windows 검색 작업에서 실행한다. |
| `CleanerDeletesSelectedTemporaryFileButLeavesLockedAndOutsideFiles`, `ServiceManagerStartsAndStopsOnlyTheDisposableWindowsService` | 기본 작업의 옵트인 제한. 격리된 임시 폴더와 일회용 서비스로 Windows 작업에서 실행한다. |
| `LiveEnvironment_ScanEachLauncher_CollectMetrics` | 읽기 전용인데 시스템 변경 테스트로 분류됐다. 기본 작업에서 실행한다. 실제 모든 스토어 게임 설치를 요구하지 않는다. |
| `FalsePositiveFilter_ExcludesInstallersAndCrashHandlers` | 임시 파일 검사. 고유 임시 디렉터리를 사용해 기본 작업에서 실행한다. 이 검사는 필터 조건의 예시이며 검색 엔진 전체를 실행하지 않는다. |
| `ScanCancellation_AbortsGracefullyWithCancellationToken` | 취소된 토큰을 쓰는 검사. 기본 작업에서 실행한다. |
| `MissingExecutable_DetectsAndSupportsRecovery` | 임시 실행 파일 모형을 쓰는 검사. 고유 이름으로 기본 작업에서 실행한다. |
| `CleanerCommand_ScansAndComputesCleanableStorage` | 읽기 전용 검사. 기본 작업에서 실행한다. |
| `BoostCommand_ExecutesBackendOptimization_CreatesSnapshotAndVerifiesActiveState`, `PowerPlan_ApplyAndRestore_VerifiesActualSystemState` | 사용 중인 시스템 전원 계획과 부스트 설정을 변경한다. 격리된 OpenTTD 복구 시나리오에서 보호된 설정을 실제 변경·복원한다. |
| `ProcessPriority_ElevateAndRestore_VerifiesActualPriorityClass` | 기존 테스트는 테스트 호스트 자체의 우선순위를 변경했다. 별도 프로세스에서 프로필 우선순위, 외부 변경 충돌, 원복을 검사하도록 변경했다. |
| `RestoreCenter_RestoresAllSnapshotItemsAndUpdatesAuditState`, `CrashRecovery_DetectsUnfinishedSessionAndRestoresBaseline`, `GameDetectionAndBoostLifecycle_ExecutesDeterministicStateTransitions` | 구형 테스트가 실제 Windows 부스트와 설정을 변경한다. Windows 복구 시나리오는 게임 감지, 최적화, 강제 종료, 복구 경고 및 두 설정 원복을 확인한다. |
| `GameProfileCommand_AddsDeletesAndPersistsProfiles`, `SettingsCommand_SavesAndLoadsConfigurationAccurately` | 기존에는 기본 사용자 프로필 및 설정 경로를 수정했다. 임시 디렉터리에 격리하고 파일을 새로 읽어 검증한다. |
| `Roblox_FullLiveLifecycle_ExecutesAccuratelyOnRealSystem` | Roblox Player 설치와 실행 환경이 필요하다. 일반 러너에는 해당 설치가 없다. |

Windows CI 수동 실행에서 `portable`, `host_integration`, `compare_performance`를 선택할 수 있다. 비교 작업은 동일 러너에서 1.x 포터블 빌드와 현재 후보를 한 번씩 실행한다. 정상 모드의 유휴 메인 창을 10초 예열한 후 20초간 측정하며 CPU는 논리 프로세서 수로 나눈다.

## Windows 포터블 검증 기록

Windows x64 포터블 후보는 `b27db4d`다. 실행 파일, SHA-256, 빌드 커밋을 함께 담은 [포터블 패키지](https://github.com/GameHaff/veloce/actions/runs/46330827594/artifacts/15337379941)를 내려받을 수 있다.

- SHA-256은 `3f4bc1b2feb85a31caf5ca314435580cf50a31132673894d719e31078de24068`이다.
- 동일 실행 파일로 Windows 안전 모드 시작과 1024×720 대시보드를 확인했다. 기본 테스트 116개가 통과했고 13개가 미실행됐으며 실패는 없었다. [Windows 빌드와 검증](https://github.com/GameHaff/veloce/actions/runs/46330827594)
- 별도 통합 실행 `f68df38`에서 임시 파일·서비스·예약 작업·프로세스 우선순위 검사 4개와 OpenTTD 강제 종료 복구가 통과했다. PresentMon 공식 ETW 기록 재생에서 표시 프레임 56개를 읽었지만, 같은 러너의 실시간 Direct3D 테스트는 프레임을 수신하지 못했다. [호스트 통합 검증](https://github.com/GameHaff/veloce/actions/runs/46330498184)

Windows Server 2025, 빌드 26100, 논리 CPU 2개인 동일 러너에서 정상 모드의 유휴 메인 창을 비교했다. 각 실행을 10초 예열한 뒤 20초 동안 한 번씩 측정했다. [원본 측정값](https://github.com/GameHaff/veloce/actions/runs/46330827594)

| 항목 | 1.x 포터블 | `b27db4d` |
|---|---:|---:|
| 메인 창 표시 | 1.604초 | 1.257초 |
| 유휴 평균 CPU | 0.8171% | 1.9807% |
| 평균 Working Set | 164.6 MiB | 165.1 MiB |
| 평균 Private Bytes | 75.1 MiB | 79.1 MiB |

이 측정에서 창 표시는 빨랐고, 유휴 CPU와 메모리 사용량은 늘었다. 유휴 CPU 목표 0.2%는 미달했다. 트레이 상주와 게임 실행 중 측정 오버헤드는 별도 검증이 필요하다.
