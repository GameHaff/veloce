# ⚡ Veloce (벨로체) - v1.0.2 with Game Discovery Engine

> **Windows Gaming & System Optimization Platform**  
> Professional, Resident, State-Driven, 100% Reversible, Fully Localized & Automatic Game Discovery.

---

## 📌 1. 제품 개요 (Overview)

**Veloce**는 단순한 "원클릭 최적화 버튼"이 아닙니다.  
설치된 게임을 자동 검색(Game Discovery)하고, 게임 실행을 감지(Game Detection)하여 최적화 상태로 전환하며, 모든 변경 전 **Snapshot(스냅샷)**을 기록하고 게임 종료 시 **이전 시스템 상태로 100% 자동 복원**하는 Windows 상주형 시스템 유틸리티입니다.

v1.0.2에서는 **Game Discovery Engine(게임 자동 검색 엔진)**이 기본 탑재되어 사용자가 일일이 게임 실행 파일(.exe)을 등록할 필요 없이 Steam, Epic, Riot, Nexon, Blizzard, EA 설치 게임을 원클릭으로 자동 감지합니다.

---

## 🎮 2. Game Discovery Engine (게임 자동 검색 엔진)

* **지원 런처**:
  * **Steam**: Registry 및 `libraryfolders.vdf`, `appmanifest_*.acf` 파싱으로 모든 드라이브의 Steam 라이브러리 자동 탐색.
  * **Epic Games**: `%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item` JSON 파싱.
  * **Riot Games**: VALORANT, League of Legends, Teamfight Tactics 등 Riot Client 설치 위치 감지.
  * **Nexon**: MapleStory, Sudden Attack, Dungeon & Fighter, KartRider: Drift, Mabinogi 등 Nexon 게임 디렉터리 자동 감지.
  * **Blizzard Battle.net**: Overwatch 2, Diablo IV, World of Warcraft, StarCraft II, Hearthstone 감지.
  * **EA App**: `C:\Program Files\EA Games`, `Electronic Arts` 설치 게임 자동 감지.
  * **사용자 정의 폴더**: 사용자가 지정한 게임 설치 폴더 검색.
* **실행 파일 검증 (Verification)**: 실제 디스크에 존재하는 유효한 `.exe` 파일만 프로필로 등록.
* **중복 제거 및 병합 (Deduplication)**: 동일 게임이 여러 경로/런처에서 발견되어도 정규화된 키로 단일 병합하며, 기존 사용자의 AutoBoost/우선순위 설정을 보존.
* **뱃지 시스템**:
  * `AUTO DISCOVERED · STEAM`, `AUTO DISCOVERED · NEXON`, `AUTO DISCOVERED · RIOT` 등
  * `MANUAL`: 사용자가 직접 추가한 게임
  * `MISSING EXECUTABLE`: 게임 삭제/이동으로 실행 파일이 부재한 경우 경고 표시.

---

## 🛡️ 3. 핵심 개발 철학 (Safety & Reversibility First)

$$\text{SAFETY} > \text{REVERSIBILITY} > \text{STABILITY} > \text{CORRECTNESS} > \text{MEASUREMENT} > \text{PERFORMANCE}$$

1. **가역성 (Reversibility)**: Veloce가 변경하는 모든 시스템 설정은 사전에 `BEFORE` 상태를 Snapshot에 기록하며, 게임 종료 시 100% 원래 상태로 되돌립니다.
2. **트랜잭션 검증 (Transaction Verification)**: 설정 적용 후 실제 시스템 상태를 재조회(`BEFORE` ➔ `TARGET` ➔ `ACTUAL`)하여 불일치 시 안전 롤백합니다.
3. **한국어 정식 지원 (Full Korean Localization)**: 한국어(`ko-KR`, 기본값) 및 영어(`en-US`) 실시간 인터페이스 전환을 지원합니다.
4. **사용자 데이터 보호 (User Data Protection)**: 개인 문서, 다운로드, 사진, 게임 세이브 데이터는 일절 건드리지 않으며 오직 안전한 임시 캐시만 처리합니다.

---

## 🧪 4. 자동화 단위 & 통합 테스트 스위트 (26/26 PASS)

```
VSTest 버전 17.11.1 (x64)
지정된 패턴과 일치한 총 테스트 파일 수는 1개입니다.

통과!  - 실패: 0, 통과: 26, 건너뜀: 0, 전체: 26, 기간: 3 s - Veloce.Tests.dll (net8.0)
```

1. `StateMachineTests.InitialState_ShouldBeIdle`: **PASS**
2. `StateMachineTests.FullGameLifecycle_TransitionsSuccessfully`: **PASS**
3. `SnapshotEngineTests.CreateAndPersistSnapshot_SavesAndRetrievesAccurately`: **PASS**
4. `GameProfileTests.Repository_SeedsDefaultGamesAndMatchesProcessName`: **PASS**
5. `GameProfileTests.Repository_CanAddCustomGameProfile`: **PASS**
6. `DebloatClassifierTests.AppxClassifier_ProtectsCoreSystemApplications`: **PASS**
7. `CleanerSafetyTests.TempCleaner_ScansWithoutExceptions`: **PASS**
8. `CleanerSafetyTests.CleanerEngine_AggregatesAllModules`: **PASS**
9. `BoostEngineTests.BoostEngine_ContainsAllOptimizersInPriorityOrder`: **PASS**
10. `BoostEngineTests.ManualBoostAndRestore_ExecutesCleanly`: **PASS**
11. `PowerPlanIntegrationTests.PowerPlan_ApplyAndRestore_VerifiesActualSystemState`: **PASS**
12. `ProcessPriorityIntegrationTests.ProcessPriority_ElevateAndRestore_VerifiesActualPriorityClass`: **PASS**
13. `RestoreVerificationTests.RestoreCenter_RestoresAllSnapshotItemsAndUpdatesAuditState`: **PASS**
14. `CrashRecoveryIntegrationTests.CrashRecovery_DetectsUnfinishedSessionAndRestoresBaseline`: **PASS**
15. `GameLifecycleIntegrationTests.GameDetectionAndBoostLifecycle_ExecutesDeterministicStateTransitions`: **PASS**
16. `LocalizationTests.LocalizationManager_KoreanDictionary_ContainsAllCriticalKeys`: **PASS**
17. `LocalizationTests.LocalizationManager_EnglishDictionary_ContainsAllCriticalKeys`: **PASS**
18. `LocalizationTests.LocalizationManager_LanguageSwitch_FiresEvent`: **PASS**
19. `CommandIntegrationTests.BoostCommand_ExecutesBackendOptimization_CreatesSnapshotAndVerifiesActiveState`: **PASS**
20. `CommandIntegrationTests.CleanerCommand_ScansAndComputesCleanableStorage`: **PASS**
21. `CommandIntegrationTests.GameProfileCommand_AddsDeletesAndPersistsProfiles`: **PASS**
22. `CommandIntegrationTests.SettingsCommand_SavesAndLoadsConfigurationAccurately`: **PASS**
23. `GameDiscoveryTests.GameDiscoveryEngine_ExecutesAllScannersWithoutExceptions`: **PASS**
24. `GameDiscoveryTests.GameDiscoveryEngine_MergeDiscovered_PreservesManualProfilesAndUserPreferences`: **PASS**
25. `GameDiscoveryTests.GameProfile_IsExecutableFound_DynamicallyDetectsMissingFiles`: **PASS**
26. `GameDiscoveryTests.GameProfile_DiscoveryBadge_FormatsCorrectly`: **PASS**

---

## 📁 5. 최종 배포 바이너리 및 구글 드라이브 동기화 경로

| 구분 | 파일 경로 | 설명 |
| :--- | :--- | :--- |
| **바탕화면 포터블 실행 파일** | [`C:\Users\PC\Desktop\벨로체\Build\Standalone\Veloce.exe`](file:///C:/Users/PC/Desktop/벨로체/Build/Standalone/Veloce.exe) | .NET 8 내장형 무설치 단일 포터블 실행 파일 (~154 MB) |
| **바탕화면 릴리스 실행 파일** | [`C:\Users\PC\Desktop\벨로체\Build\Release\Veloce.exe`](file:///C:/Users/PC/Desktop/벨로체/Build/Release/Veloce.exe) | .NET 8 런타임 환경용 초경량 릴리스 실행 파일 (~151 KB) |
| **구글 드라이브 실시간 자동 백업** | `G:\내 드라이브\Veloce\Veloce.exe` | 최신 빌드가 자동 백업되는 구글 드라이브 파일 |
| **자동 빌드 & 구글 드라이브 백업 스크립트** | [`C:\Users\PC\Desktop\벨로체\Build\Publish-And-Backup.ps1`](file:///C:/Users/PC/Desktop/벨로체/Build/Publish-And-Backup.ps1) | 빌드 및 구글 드라이브 원클릭 동기화 스크립트 |
| **원클릭 설치 스크립트** | [`C:\Users\PC\Desktop\벨로체\Installer\Install-Veloce.ps1`](file:///C:/Users/PC/Desktop/벨로체/Installer/Install-Veloce.ps1) | 바로가기 자동 생성 및 설치 스크립트 |
| **안전 삭제 스크립트** | [`C:\Users\PC\Desktop\벨로체\Installer\Uninstall-Veloce.ps1`](file:///C:/Users/PC/Desktop/벨로체/Installer/Uninstall-Veloce.ps1) | 데이터 보존 선택형 안전 언인스톨러 |
