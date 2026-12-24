# Veloce (벨로체)

Windows 게임 감지, 최적화 및 복원을 위한 C# WPF 애플리케이션입니다.

> **현재 개발 상태**: 버전 `v2.0.0` (개발 중) · 활성 개발 브랜치 `feat/veloce-2.0-roadmap` · 런타임 `.NET 10` (WPF, Windows x64) · [변경 이력](CHANGELOG.md) · [개발 현황](Docs/VELOCE_2_DEVELOPMENT.md) · [Windows 빌드 가이드](BUILD.md)

## 설치

Inno Setup 기반 Windows 인스톨러로 설치할 수 있습니다. 기존 버전을 덮어쓰는 업그레이드를 지원하고, 제거할 때는 설정·스냅샷 같은 사용자 데이터를 함께 지울지 선택할 수 있습니다. Veloce 본체(`Veloce.exe`)는 일반 사용자 권한(`asInvoker`)으로 안전하게 실행되며, 전원 계획 전환이 필요할 때만 검증된 동반 프로세스(`Veloce.PowerBroker.exe`)를 통해 UAC 승인을 요청합니다. 설치 없이 사용하는 포터블 배포판(`Veloce.exe` + `Veloce.PowerBroker.exe` ZIP 번들)은 Windows CI 아티팩트 및 릴리스로 제공됩니다.

## 🎮 2. Game Discovery Engine (게임 자동 검색 엔진)

* **지원 런처**:
  * **Steam**: Registry 및 `libraryfolders.vdf`, `appmanifest_*.acf` 파싱으로 모든 드라이브의 Steam 라이브러리 자동 탐색.
  * **Epic Games**: `%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item` JSON 파싱.
  * **Riot Games**: VALORANT, League of Legends, Teamfight Tactics 등 Riot Client 설치 위치 감지.
  * **Nexon**: MapleStory, Sudden Attack, Dungeon & Fighter, KartRider: Drift, Mabinogi 등 Nexon 게임 디렉터리 자동 감지.
  * **Blizzard Battle.net**: Overwatch 2, Diablo IV, World of Warcraft, StarCraft II, Hearthstone 감지.
  * **EA App**: `C:\Program Files\EA Games`, `Electronic Arts` 설치 게임 자동 감지.
  * **사용자 정의 폴더**: 사용자가 지정한 게임 설치 폴더 검색.
  * **GOG**와 **Roblox Player**: 레지스트리 설치 기록 또는 Roblox 버전 디렉터리에서 등록한다. Roblox 자동 검색 프로필은 업데이트 후에도 자동 부스트·복원 선택을 유지한다.
  * **Xbox / Microsoft Store**와 **Ubisoft Connect**: 접근 가능한 `MicrosoftGame.config` 또는 설치 정보에 실행 파일이 등록된 타이틀을 검색한다. 실행 파일을 확인할 수 없는 게임은 수동 등록할 수 있다.
* **실행 파일 검증 (Verification)**: 실제 디스크에 존재하는 유효한 `.exe` 파일만 프로필로 등록.
* **중복 제거 및 병합 (Deduplication)**: 동일 게임이 여러 경로/런처에서 발견되어도 정규화된 키로 단일 병합하며, 기존 사용자의 AutoBoost/우선순위 설정을 보존.
* **뱃지 시스템**:
  * `AUTO DISCOVERED · STEAM`, `AUTO DISCOVERED · NEXON`, `AUTO DISCOVERED · RIOT` 등
  * `MANUAL`: 사용자가 직접 추가한 게임
  * `MISSING EXECUTABLE`: 게임 삭제/이동으로 실행 파일이 부재한 경우 경고 표시.

---

## 게임 성능과 세션

게임 성능 화면은 **빠른 측정**과 **고급 실험(전원 계획·6회차 반복 비교)**의 2단 구조로 제공됩니다. 공식 PresentMon 2.6.0 Windows x64 콘솔 실행 파일을 원클릭 자동 다운로드(SHA-256 검증·경로 영구 저장)하거나 직접 선택해 측정할 수 있으며, 인게임 전역 단축키(`Ctrl+Shift+F10`)와 게임 시작 후 자동 측정(시작 지연 `30초/60초/120초` 프리셋)을 지원합니다. 표시 프레임과 제출 프레임은 각각 다른 지표로 보고하며, 서로 다른 지표로 수집한 두 세션은 비교하지 않습니다. [측정 방식과 Windows 검증](Docs/VELOCE_2_DEVELOPMENT.md)

## 🛡️ 3. 핵심 개발 철학 (Safety & Reversibility First)

$$\text{SAFETY} > \text{REVERSIBILITY} > \text{STABILITY} > \text{CORRECTNESS} > \text{MEASUREMENT} > \text{PERFORMANCE}$$

1. **가역성 (Reversibility)**: Veloce가 변경하는 모든 시스템 설정은 사전에 `BEFORE` 상태를 Snapshot에 기록하며, 게임 종료 시 복원 결과를 확인합니다. 다른 프로그램 또는 사용자가 대상 설정을 바꾸면 이를 충돌로 기록합니다.
2. **트랜잭션 검증 (Transaction Verification)**: 설정 적용 후 실제 시스템 상태를 재조회(`BEFORE` ➔ `TARGET` ➔ `ACTUAL`)하여 불일치 시 안전 롤백합니다.
3. **한국어 정식 지원 (Full Korean Localization)**: 한국어(`ko-KR`, 기본값) 및 영어(`en-US`) 실시간 인터페이스 전환을 지원합니다.
4. **사용자 데이터 보호 (User Data Protection)**: 개인 문서, 다운로드, 사진, 게임 세이브 데이터는 일절 건드리지 않으며 오직 안전한 임시 캐시만 처리합니다.

---
