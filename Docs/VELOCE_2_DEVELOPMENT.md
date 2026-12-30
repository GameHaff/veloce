# Veloce 2.0 개발 현황

통합 개발 브랜치는 `development/veloce-2.0`이다. UI와 게임 세션 개선을 포함한 `2fc6b97` 위에 .NET 10 전환 커밋 `1d6bd74`가 있으므로 별도 병합은 필요하지 않았다. 기존 C#과 WPF를 사용한다. C++ 코드는 Windows 러너에서 Direct3D 프레임을 생성하는 테스트에만 사용한다.

| 단계 | 구현 범위 | 남은 검증과 기능 |
|---|---|---|
| P0 | 시스템 설정의 이전 값과 목표 값을 변경 전에 영구 저장한다. API의 확인된 적용값이 목표와 달라 실패한 경우에도 확인된 값을 기준으로 안전하게 롤백한다. 프로세스 복원 시 열린 핸들의 프로세스 생성 시간을 다시 확인한다. | 물리 전원 차단과 모든 API 실패 지점 실환경 검증. |
| P1 | PresentMon 표시 프레임, 제출 프레임 대체 측정, FPS·Low·프레임타임·JSON, 성능 보고서와 게임별 비교 기준을 제공한다. GPU 작업과 긴 프레임의 동반 증가, 커밋 메모리 압박을 근거와 함께 원인 후보로 제시한다. | 실제 GPU에서의 실시간 표시 프레임, 전체 센서 및 병목 분석, 반복한 동일 장면 비교와 계측 오버헤드. |
| P2 | Win32로 동시 세션을 추적한다. 후속 게임은 자체 프로세스 우선순위만 적용하고, 공유 설정은 마지막 게임 종료까지 유지한다. 배터리 사용 중 우선순위 상승을 끌 수 있다. GOG, Roblox Player, Xbox·Microsoft Store 및 Ubisoft Connect의 접근 가능한 설치 기록을 검색한다. | 패키지 보호가 걸린 타이틀, 게임별 공유 설정 합성, 측정값 기반 실시간 정책, 세분화된 런처와 게임 프로세스 구분. |
| P3 | Windows 예약 작업의 최근·다음 실행을 확인하고, 보호 범위를 제외한 작업을 관리자 권한으로 백업·변경·복원한다. DXGI에서 GPU 제조사와 전용 메모리를 읽고 Windows의 공식 게임별 그래픽 설정 화면을 연다. | 벤더 전용 드라이버 설정, 추가 서비스 의존성과 시작 프로그램·정리 상세 검증. |
| P4 | 트레이에서 시작하면 첫 창 열기까지 WPF 창을 만들지 않는다. 활성 페이지에 해당하는 화면만 생성한다. 대시보드는 게임이 없을 때 10초 간격으로 갱신하며, 게임 중에는 설정된 주기를 사용한다. GPU 엔진은 재사용하는 Windows PDH 쿼리로 읽는다. | 실제 게임의 프레임 측정 오버헤드, 장시간 누수와 GC, 자원 목표 달성 여부. |
| P5 | 기존 WPF에서 라이브 표시 FPS, 성능 비교, 예약 작업과 복구 정보를 연결했다. 한국어와 영어에 새 기능 설명을 제공한다. | 실제 게임에서 테마·DPI·해상도 전체 조합과 장시간 상호작용 검증. |

## FPS 계산과 의존성

PresentMon 2.6.0 Windows x64 공식 콘솔 실행 파일은 성능 화면에서 사용자가 선택한다. ETW 캡처에 필요한 Windows 권한은 PC 환경에 따라 다르다. PresentMon의 MIT 라이선스를 적용하며 현재 배포에는 해당 실행 파일을 포함하지 않는다. OptimizerDuck의 공개 문서에서 예약 작업 탐색과 항목별 복구 방식을 참고했다. 이 프로젝트는 GPLv3를 명시하며 소스 코드는 사용하지 않았다. Veloce의 세션별 프레임 기록은 해당 프로젝트의 설정 변경 중심 기능에 추가되는 측정 방식이다. [OptimizerDuck 문서](https://github.com/itsfatduck/optimizerDuck#readme) [PresentMon 콘솔 문서](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md)

캡처 대상 PID와 표본이 가장 많은 하나의 스왑 체인에서 드롭되지 않은 표시 프레임 간격을 사용한다. 표시 시점을 받지 못하면 같은 실행 프로세스에서 제출 시점으로 새로 캡처한다. 두 시계열은 이름과 저장 지표가 다르며 교차 비교할 수 없다. 평균 FPS는 `1000 / 평균 간격(ms)`이다. 1%와 0.1% Low는 각각 가장 느린 해당 구간의 평균 간격에 같은 식을 적용하며 최소 표본은 100프레임과 1,000프레임이다. P95, P99, P99.9는 최근접 순위이며 긴 프레임은 `max(33.333 ms, 중앙값 × 2)`를 넘는 표본이다. 비교는 사용자가 지정한 기준을 게임별로 저장한 뒤 같은 실행 파일을 대상으로 수행한다. 버전 또는 사용자가 입력한 장면과 옵션이 다르거나 두 캡처의 실측 구간이 20초 미만이면 참고 비교로 표시한다.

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

Windows CI 수동 실행에서 `portable`, `host_integration`, `compare_performance`를 선택할 수 있다. 비교 작업은 동일 러너에서 1.x 포터블 빌드, 직전 2.0 기준 빌드, 후보 빌드를 한 번씩 실행한다. 유휴 메인 창을 10초 예열한 후 60초간 측정한다. 두 2.0 빌드는 트레이에서 바로 시작해 별도로 120초씩 측정한다. CPU는 논리 프로세서 수로 나눈다.

## Windows 포터블 검증 기록

### 트레이 상주 경량화

트레이 프로세스는 등록된 게임의 시작과 종료를 추적한다. 자동 부스트·복원 설정에 따라 시스템 변경을 적용하고, 세션과 결과를 저장한다. 시작 시 미완료 스냅샷을 검사해 다음에 창을 열 때 복구가 필요한지를 보여준다. 트레이에서 일반적인 대시보드 계측은 일시 정지한다. 사용자가 시작한 성능 캡처는 해당 세션 동안 계속 진행한다.

Windows 셸 알림 아이콘은 일반 Win32 메시지 창을 사용한다. WPF 테마와 화면은 첫 창 열기까지 로드하지 않으며, 트레이 메뉴에서 숨기면 창을 닫고 게임 감지를 이어간다. 실제 Windows GUI에서 아이콘 등록, 창 열기, 메뉴에서 숨기기, 다시 열기 및 정상 종료를 검증했다. [Windows GUI](https://github.com/GameHaff/veloce/actions/runs/46440081371/artifacts/15388654053)

동일 Windows Server 2025 러너에서 `1ae3a6a`와 `0afe5d4`를 비교했다. 트레이로 바로 시작한 경우 120초 평균 Working Set은 74.3 → 56.0 MiB, Private Bytes는 18.8 → 14.9 MiB, CPU는 0.3629 → 0.1620%였다. 열린 창의 60초 평균 Working Set은 157.4 → 142.3 MiB, Private Bytes는 70.3 → 64.9 MiB, CPU는 0.2725 → 0.4543%였다. 창을 연 뒤 숨긴 상태의 RAM은 별도로 측정해야 한다. [원본 측정값](https://github.com/GameHaff/veloce/actions/runs/46440081371/artifacts/15390785086)

`0afe5d4`의 포터블 실행 파일은 134.4 MiB이며 SHA-256은 `50e629b54ca5c74803b9f063e8f8537a934e6c3f3629f2f6a94da0183cbe18ac`이다. Windows 빌드, 설치, 기본 테스트 122개와 GUI 검증이 통과했다. 바로 전 후보 `0c7d79b`에서 OpenTTD 강제 종료 후 복원을 포함한 호스트 통합 실행도 통과했다. [포터블 다운로드](https://github.com/GameHaff/veloce/actions/runs/46440081371/artifacts/15387553455) · [호스트 통합 실행](https://github.com/GameHaff/veloce/actions/runs/46437888396)

### 유휴 자원 사용량 개선

`1ae3a6a`에서 관리 항목과 새 게임 설치 검색을 페이지 첫 방문으로 옮겼다. 등록된 게임 감지와 복구는 시작 시 활성화된다. 창 최소화와 트레이 상주 중 대시보드 계측을 중단하며, 진행 중인 성능 캡처는 그 자체의 계측을 계속한다.

동일 Windows Server 2025 러너의 논리 CPU 2개에서 10초 예열 후 각 모드를 한 번씩 측정했다. 메모리는 프로세스 Working Set 기준이다. [원본 측정값](https://github.com/GameHaff/veloce/actions/runs/46434178792/artifacts/15386714134)

| 항목 | 1.x | 직전 2.0 `ae00eb1` | `1ae3a6a` |
|---|---:|---:|---:|
| 열린 유휴 창 평균 CPU | 0.6605% | 0.8159% | 0.5834% |
| 열린 유휴 창 평균 Working Set | 164.4 MiB | 174.6 MiB | 157.5 MiB |
| 트레이 시작 평균 CPU | 미측정 | 0.1422% | 0.1487% |
| 트레이 시작 평균 Working Set | 미측정 | 103.7 MiB | 70.4 MiB |

열린 창은 CPU 0.2% 목표를 넘었다. 트레이에서는 이번 측정에서 CPU와 메모리 목표를 충족했다. 같은 계측 주기를 적용한 직전 후보 `0e27063`에서는 트레이 CPU가 0.3231%였다. 물리 PC, 창을 사용한 뒤 트레이로 전환한 경우 및 장시간 상주는 별도로 확인해야 한다. [직전 후보 측정](https://github.com/GameHaff/veloce/actions/runs/46434065126/artifacts/15385863889)

Windows Release 빌드와 설치·업그레이드, 기본 테스트 122개, 실제 WPF GUI·키보드 탐색, 두 언어와 두 테마의 페이지 생성 검증, 실시간 GPU 계측과 OpenTTD 복구가 통과했다. 포터블 `Veloce.exe`의 SHA-256은 `a2d68ef0ea154bae620ca333057309a620a13c4c55c4a16b23d256a9c710302a`다. [Windows CI](https://github.com/GameHaff/veloce/actions/runs/46434178792) · [포터블 다운로드](https://github.com/GameHaff/veloce/actions/runs/46434178792/artifacts/15387141264)

### 이전 2.0 후보

Windows x64 포터블 실행 파일의 소스는 `ae00eb1`이다. Windows에서 Release 빌드, 안전 모드 시작과 키보드 성능 페이지 탐색, 새 설치와 업그레이드가 통과했다. 기본 테스트 135개 중 122개 통과, 13개 미실행, 실패 0개다. [Windows 검증](https://github.com/GameHaff/veloce/actions/runs/46369137866) · [포터블 다운로드](https://github.com/GameHaff/veloce/actions/runs/46369137866/artifacts/15354370005)

실행 파일 SHA-256은 `86a334ec4db2ea9311981e1324a6c88f841cdc7c8baed64bccbc255f112b3258`이다. Windows 통합 검증 작업에서 기본 테스트의 13개 미실행 항목 중 7개를 별도로 실행한다. 나머지 6개는 위 표에 적은 구형 시스템 변경 경로 5개와 실제 Roblox 설치가 필요한 검사 1개다. OpenTTD 강제 종료 후 복원 시나리오가 구형 전원·복구 테스트 경로의 일부를 검증한다. [호스트 통합 검증](https://github.com/GameHaff/veloce/actions/runs/46368601448)

동일 Windows Server 2025 러너에서 유휴창 표시 시간은 1.787초에서 1.364초, 평균 CPU는 1.5891%에서 1.8674%, Working Set은 161.8 MiB에서 173.7 MiB를 기록했다. 후보를 트레이에서 120.88초 측정한 평균은 CPU 0.1616%, Working Set 102.7 MiB, Private Bytes 31.7 MiB였다. 이 한 번의 측정에서 트레이 CPU는 목표 범위였고 메모리는 100 MiB 목표를 넘었다. [원본 측정값](https://github.com/GameHaff/veloce/actions/runs/46369137866/artifacts/15354131398)

동일 소스를 다른 Windows 러너에서 반복 측정했을 때, 유휴창 표시는 1.283초에서 1.180초, CPU는 1.2845%에서 1.8683%, Working Set은 160.3 MiB에서 175.1 MiB였다. 트레이에서 120.48초 평균 CPU는 0.2464%, Working Set은 101.7 MiB였다. 두 번의 트레이 측정에서 CPU는 0.2% 목표의 위아래로 변동했고 Working Set은 두 번 모두 목표를 넘었다. [반복 측정값](https://github.com/GameHaff/veloce/actions/runs/46368601448/artifacts/15354445867)

Windows 호스트에서 PresentMon이 실시간 Direct3D 제출 프레임 1,846개를 수집했다. 같은 러너는 실시간 표시 시점을 제공하지 않았다. 표시 지표 경로는 공식 ETW 파일을 재생해 56개 프레임으로 확인했다. OpenTTD 강제 종료 후 재실행에서 복구 경고가 표시됐으며 전원 계획과 Game Mode의 원복을 시스템에서 확인했다. 일회용 서비스와 그에 의존하는 서비스, 예약 작업, 임시 파일, 프로세스 우선순위에 대한 검사도 통과했다. [프레임 데이터](https://github.com/GameHaff/veloce/actions/runs/46368601448/artifacts/15354081518) · [복구 증거](https://github.com/GameHaff/veloce/actions/runs/46368601448/artifacts/15353857409) · [시스템 관리 테스트](https://github.com/GameHaff/veloce/actions/runs/46368601448/artifacts/15353284006)

호스트 통합 실행의 모든 작업이 통과했다. 검색 검증은 서명을 확인해 설치한 Steam·Epic 클라이언트, OpenTTD 실행 파일, 테스트 매니페스트를 사용했다. 익명 SteamCMD 설치 시도에서는 게임 설치를 확인하지 못했다. Xbox와 Ubisoft의 새 검색 경로는 Windows에서 모의 설치 기록으로 검증했다. [검색 검증 기록](https://github.com/GameHaff/veloce/actions/runs/46368601448/artifacts/15353883184)

### 이전 검증 기록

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

## 전원 계획 실험 검증

1. 등록한 게임 하나를 실행하고 **성능**에서 대상과 재현할 장면을 선택한다. 해상도, 그래픽 설정, 프레임 제한을 메모한다. 공식 PresentMon 2.6.0 x64 콘솔 실행 파일을 고른다.
2. **반복 실험**에서 원래 계획(A)으로 두 번 측정한다. 같은 장면에서 A→B, B→A 순서로 두 쌍을 측정한다. B는 **사용 가능한 전원 계획 보기**에서 계획을 선택하고 **전원 계획 변경 검토**에서 동의해야 적용된다. 마지막 A 앞에는 **측정 중지 및 전원 계획 복원**을 누른다.
3. %LOCALAPPDATA%/Veloce/Performance의 세션 ID·캡처 ID별 프레임 JSON에 원자료와 조건이 남는다. 짧거나 손상된 기록, 표시/제출 불일치, 수집기·OS/드라이버·전원 공급 조건이 다른 회차는 비교에서 제외한다. 동일 장면, 렌더링 설정, 열 상태는 사용자가 확인해야 한다. p99의 A/A 차이와 회차별 B−A를 확인한다.
4. 콘솔의 별도 Windows 조회(`powercfg /getactivescheme`)로 미리보기 전후와 중지 후를 확인한다. Windows 호스트 통합의 crash-recovery 작업은 폐기 가능한 러너에서 복제한 임시 계획으로 동의 전 무변경, 단건 변경, 강제 종료와 재시작 후 복원을 검사한다. 실기에서는 전체 순서를 한국어/영어 및 다크/라이트에서 키보드로 반복하고 표시 프레임, 전원 정책, 외장 GPU, 배터리를 따로 확인한다.

이전 프로필의 자동 부스트 및 우선순위 값은 읽고 저장할 수 있다. 게임 시작에서 그 값만으로 전원 계획이나 다른 설정을 쓰지 않는다. 일반 복구 UI는 이전 최적화 항목을 계속 복원한다. 실험이 중단돼 저널이 남으면 복구 화면에서 확인할 수 있다. 외부 프로그램이 새 값을 쓰면 자동 복원에 앞서 충돌을 표시한다. 이 실험은 동일한 Veloce 인스턴스의 게임 세션을 조정하며 여러 Windows 로그인 계정에 걸친 시스템 전역 작업의 배타성을 보장하지 않는다.

휴지통 정리(P04)는 Windows의 항목 수와 크기 조회를 사용한다. 사용자가 휴지통을 직접 선택하고 Windows 확인을 거쳐야 비운다. AppX 제거(P05)는 제거 명령과 정확한 패키지 ID 조회가 성공하고 패키지가 없는 경우에만 확인 완료로 기록한다.

## Windows 실기 QA 검증 절차 (수동 동의 정책 기준)

Veloce 2.0은 수동 동의 정책(`Passive detection alone is never consent to mutate Windows.`)을 엄격히 따른다. 자동 감지 단계만으로는 전원 계획·우선순위 등 Windows 설정을 변경하지 않으므로, 실기 QA에서는 반드시 아래 두 단계를 분리해 판정한다.

### 1단계: 수동 감지 검증 (Passive Detection)
1. 테스트 전 현재 활성 전원 계획(`powercfg /getactivescheme`)을 기록한다.
2. Veloce 정상 모드에서 테스트 게임(예: `Scripts/Get-WindowsTestGame.ps1`의 OpenTTD 15.3)을 실행한다.
3. 게임 실행 감지 로그와 세션 추적을 확인한 뒤 게임을 종료한다.
4. 종료 시 기록된 세션 스냅샷이 **`0 items`, `IsActive: false`**인지 확인하고, `powercfg /getactivescheme` 결과가 테스트 전과 **100% 동일(무변경)**한지 확인한다.
   - 이 단계에서 스냅샷이 `0 items`로 종료되는 것은 결함이 아니라 **수동 동의 정책이 정상 동작한 결과**다.

### 2단계: 수동 Boost / 복원 검증 (Explicit Boost & Restore)
1. 테스트 게임이 실행 중일 때 사용자가 명시적으로 **Boost 실행**(또는 **전원 계획 실험 동의**)을 수행한다.
2. 스냅샷에 **`BEFORE → TARGET → ACTUAL`** 값이 기록되고 실제 Windows 설정이 목표 값으로 반영되었는지 확인한다.
3. 명시적 **복원** 또는 게임 종료/크래시 복구 후 **`IsRestored: true`, `IsActive: false`**와 함께 원래 전원 계획·설정이 **100% 일치**하는지 확인한다. (CI 기준 자동화: `Scripts/Test-WindowsCrashRecovery.ps1`)

### PresentMon 캡처 검증 판정 기준
- 로컬 Windows 환경에서 Visual Studio C++ 빌드 도구(`cl.exe`)가 미설치되어 있거나 `config.json`의 `EnableAutoPerformanceCapture`가 `false`(또는 미설정 기본값)인 경우, 이를 **실패가 아닌 `미수행(사유 명시)`**으로 구분한다.
- `./Scripts/Test-WindowsFrameCapture.ps1 -Local`은 위 조건을 점검해 `WindowsIntegrationResults/frame-capture-status.json`에 `status: "not_executed"`와 구체적인 사유를 기록하고 정상 종료(`exit 0`)한다.
- 실제 FPS/프레임타임 캡처는 CI Windows 러너의 `performance` 통합 작업, 또는 로컬에서 `EnableAutoPerformanceCapture: true` / 수동 캡처 단축키(`Ctrl+Shift+F10`)로 별도 확인한다.

