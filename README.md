<div align="center">
  <img src="Source/Veloce.App/Assets/Veloce-Icon-512.png" alt="Veloce" width="96" height="96" />
  <h1>Veloce (벨로체)</h1>
  <p><strong>Windows 게임을 자동 감지·최적화하고 스냅샷으로 안전하게 복원하는 게이밍 시스템 최적화 도구</strong></p>
  <p><em>A safe, reversible Windows gaming &amp; system optimization platform built with C# WPF (.NET 10).</em></p>

  <p>
    <a href="https://github.com/GameHaff/veloce/releases">
      <img src="https://img.shields.io/github/v/release/GameHaff/veloce?include_prereleases&label=Pre-release&color=38bdf8" alt="Pre-release" />
    </a>
    <a href="https://github.com/GameHaff/veloce/releases/latest">
      <img src="https://img.shields.io/github/v/release/GameHaff/veloce?label=Stable&color=22c55e" alt="Stable" />
    </a>
    <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20(x64%20%C2%B7%20ARM64)-0078D4" alt="Platform" />
    <img src="https://img.shields.io/badge/Runtime-.NET%2010%20%C2%B7%20C%23%20WPF-512BD4" alt="Runtime" />
    <img src="https://img.shields.io/badge/Languages-%ED%95%9C%EA%B5%AD%EC%96%B4%20%C2%B7%20English-1f2937" alt="Languages" />
  </p>

  <p>
    <a href="https://github.com/GameHaff/veloce/releases">다운로드</a> ·
    <a href="#주요-기능">주요 기능</a> ·
    <a href="#설치-및-실행">설치 및 실행</a> ·
    <a href="#핵심-설계-원칙">안전 설계</a> ·
    <a href="#프로젝트-구조">프로젝트 구조</a> ·
    <a href="CHANGELOG.md">변경 이력</a> ·
    <a href="BUILD.md">빌드 가이드</a>
  </p>
</div>

> [!NOTE]
> **현재 개발 상태**: 프리릴리즈 `v2.0.0-rc.2` (`Pre-release`) · 안정판 `v1.0.9` (`Latest`) · 활성 개발 브랜치 `feat/veloce-2.0-roadmap` · 런타임 `.NET 10` (WPF) · [개발 현황](Docs/VELOCE_2_DEVELOPMENT.md)

## 소개

**Veloce**는 단순한 "원클릭 레지스트리 변경" 유틸리티가 아닙니다.  
설치된 게임을 **자동 검색**하고 실행을 감지해 최적화 상태로 전환하며, 모든 변경 전에 **Snapshot(스냅샷)**을 기록하고 게임 종료 시 **이전 시스템 상태로 안전하게 복원**하는 Windows 상주형 시스템 유틸리티입니다.

- **전 과정 가역 설계**: 변경 전 `BEFORE` 상태 기록, 적용 후 `ACTUAL` 재검증, 외부 변경 충돌 감지
- **저부하 시스템 트레이 상주**: Windows CI 측정 기준 대기 시 CPU 약 `0.14%` (2코어), Private RAM 약 `15 MiB`
- **완벽한 한국어·영어 지원**: 기본 한국어(`ko-KR`) 및 영어(`en-US`) 실시간 전환

---

## 주요 기능

| 영역 | 설명 |
| :--- | :--- |
| **대시보드 & 실시간 텔레메트리** | 12컬럼 Bento 대시보드, CPU/GPU/RAM 실시간 모니터링 및 스파크라인, 현재 게임/복원 상태 요약 |
| **게임 자동 검색 엔진** | 주요 PC 런처 12종+(HoYoPlay·서브컬쳐 PC 게임 포함) 및 사용자 정의 폴더 자동 탐색, 비게임 런처/유틸리티 자동 제외, 중복 병합 |
| **PresentMon 성능 측정** | 공식 PresentMon 2.6.0 원클릭 다운로드(SHA-256 검증), 인게임 전역 단축키, 측정 시간 사용자 지정(`10~600초`), 빠른 측정 / 고급 실험 2단 구조 |
| **시스템 관리 & 안전 정리** | 부스트, 서비스, 시작 프로그램, 예약 작업, 디블로트, 보안, 안전 정리 자동 분석 및 잠긴 임시 파일 사전 필터(개인 데이터 무접촉) |
| **스냅샷 & 세션 이력** | 전체 변경 기록·스냅샷 복원 지점 관리, 외부 변경 충돌 표시, 게임 성능 세션 검색·비교 및 JSON 내보내기 |
| **Obsidian Precision UI & 모션** | 다크/라이트 테마, 확장/축소 사이드바(`232px ↔ 60px`), 고주사율(`60~144fps`) OS 연동 모션·토글 슬라이더 애니메이션, `Ctrl+K` 커맨드 팔레트 |

### 게임 자동 검색 엔진 (Game Discovery Engine)

| 런처 / 소스 | 탐색 방식 및 특징 |
| :--- | :--- |
| **Steam** | 레지스트리, `libraryfolders.vdf`, `appmanifest_*.acf` 파싱으로 모든 드라이브 자동 탐색 |
| **Epic Games** | `%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item` JSON 파싱 |
| **Riot Games** | VALORANT, League of Legends, Teamfight Tactics 등 Riot Client 설치 위치 감지(런처 유지 시 로비 대기·무활동 자동 복원 지원) |
| **Nexon** | MapleStory, Sudden Attack, Dungeon & Fighter, KartRider: Drift, Mabinogi 등 자동 감지 |
| **Blizzard Battle.net** | Overwatch 2, Diablo IV, World of Warcraft, StarCraft II, Hearthstone 감지 |
| **EA App** | `C:\Program Files\EA Games`, `Electronic Arts` 설치 게임 감지 |
| **GOG · Roblox Player** | 레지스트리 설치 기록 및 Roblox 버전 디렉터리 탐색(업데이트 후에도 AutoBoost 설정 유지) |
| **HoYoPlay & 서브컬쳐 PC 게임** | 붕괴: 스타레일, 원신, 젠레스 존 제로, 붕괴3rd, 명조, 니케, 소녀전선 2 등 인게임 실행 파일 자동 감지(런처 제외) |
| **Xbox / Microsoft Store · Ubisoft Connect** | 접근 가능한 `MicrosoftGame.config` 및 설치 정보의 실행 파일 탐색(미확인 항목은 수동 등록 가능) |
| **사용자 정의 폴더** | 사용자가 직접 지정한 게임 설치 폴더 검색 |

- **실행 파일 검증 및 비게임 제외**: 실제 디스크에 존재하는 유효한 `.exe`만 등록하고, 헬퍼·런처(`NexonPlug`, `HYP`, `LeagueClient`, `Minecraft Launcher` 등) 및 유틸리티(`Lossless Scaling` 등)는 자동 제외합니다.
- **중복 제거 및 병합**: 동일 게임이 여러 경로·런처에서 발견되어도 정규화된 키로 단일 병합하며 기존 AutoBoost·우선순위 설정을 보존합니다.
- **상태 뱃지**: `AUTO DISCOVERED · <LAUNCHER>`, `MANUAL`(직접 등록), `MISSING EXECUTABLE`(삭제/이동 경고)로 출처를 구분합니다.

### 게임 성능 측정 (PresentMon 통합)

- **2단 구조 UI**: 일반 사용자를 위한 **빠른 측정**과 전원 계획·6회차 반복 비교를 위한 **고급 실험**을 분리해 제공합니다.
- **간편 설치 & 자동 인식**: Windows x64 인스톨러에서 공식 **Intel PresentMon 2.6.0 x64**(MIT 라이선스, `LICENSE.txt`·`THIRD_PARTY.txt` 동봉)를 **기본 체크된 선택 항목**으로 함께 설치할 수 있으며, 설치 시 `{app}\Tools` 경로를 앱이 자동으로 인식합니다. 포터블 사용 시에는 성능 화면에서 원클릭 자동 다운로드(SHA-256 검증·경로 영구 저장)하거나 직접 지정할 수 있습니다.
- **인게임 제어**: 전역 단축키(`Ctrl+Shift+F10`)와 게임 시작 후 자동 측정(시작 지연 `30초 / 60초 / 120초` 프리셋)을 지원합니다.
- **정확한 비교 기준**: 표시 프레임과 제출 프레임을 별도 지표로 관리하며, 서로 다른 지표로 수집한 두 세션은 비교하지 않습니다.  
  → 자세한 측정 방식과 검증 기준은 [개발 현황 문서](Docs/VELOCE_2_DEVELOPMENT.md)를 참고하세요.

### Obsidian Precision UI & 편의 기능

- **현대적인 데스크톱 셸**: 커스텀 `WindowChrome` 타이틀바, Windows 11 둥근 모서리, 확장/축소(`232px ↔ 60px`) 사이드바, 다크/라이트 테마 실시간 전환
- **모션 애니메이션**: OS 애니메이션 설정을 기본으로 따르며, 설정에서 `시스템 설정 따름 / 켜기 / 끄기` 3단 모드로 제어할 수 있습니다.
- **키보드 중심 탐색**: `Ctrl+K` 커맨드 팔레트, 통합 Detail Drawer, Lucide 스타일 통일 벡터 아이콘(`Themes/Icons.xaml`)
- **조용한 업데이트 알림**: GitHub Releases에서 새 버전을 확인해 알림만 표시하며 자동 설치는 하지 않습니다.

---

## 설치 및 실행

[GitHub Releases](https://github.com/GameHaff/veloce/releases)에서 용도에 맞는 배포 파일을 내려받을 수 있습니다. 모든 배포 파일은 무결성 확인용 `.sha256` 체크섬과 함께 제공됩니다.

| 배포 파일 | 대상 / 용도 |
| :--- | :--- |
| `Veloce-Setup-win-x64.exe` | Windows x64 표준 설치 프로그램(Inno Setup, 업그레이드·데이터 선택 삭제·PresentMon 2.6.0 x64 기본 선택 설치 지원) |
| `Veloce-portable-win-x64.zip` | Windows x64 포터블 번들 (`Veloce.exe` + `Veloce.PowerBroker.exe`) |
| `Veloce-portable-win-arm64.zip` | Windows ARM64 포터블 번들 |
| `Veloce.exe` / `Veloce.PowerBroker.exe` | Windows x64 단독 실행 파일 |
| `*.sha256` | 배포 파일 무결성 검증용 SHA-256 체크섬 |

> **관리자 권한 실행 구조**: Veloce 본체(`Veloce.exe`)는 시작 시 관리자 권한(`requireAdministrator`)을 요청해 PresentMon 프레임 측정 및 시스템 최적화를 추가 UAC 팝업 없이 실행합니다. `Veloce.PowerBroker.exe` 화이트리스트·보호 서비스 차단·스냅샷 가역성·수동 동의 정책은 그대로 유지됩니다.

---

## 핵심 설계 원칙

$$\text{SAFETY} > \text{REVERSIBILITY} > \text{STABILITY} > \text{CORRECTNESS} > \text{MEASUREMENT} > \text{PERFORMANCE}$$

1. **가역성 (Reversibility)**: 모든 시스템 설정 변경 전에 `BEFORE` 상태를 스냅샷에 기록하며, 게임 종료 시 복원 결과를 확인합니다. 다른 프로그램이나 사용자가 대상 설정을 바꾸면 충돌로 기록합니다.
2. **트랜잭션 검증 (Transaction Verification)**: 설정 적용 후 실제 시스템 상태를 재조회(`BEFORE` ➔ `TARGET` ➔ `ACTUAL`)해 불일치 시 안전하게 롤백합니다.
3. **보호 규칙 (Protection Rules)**: Riot Vanguard 등 안티치트와 핵심 Windows 서비스를 보호 목록으로 차단해 시스템·게임 안정성을 지킵니다.
4. **사용자 데이터 보호 (User Data Protection)**: 개인 문서, 다운로드, 사진, 게임 세이브 데이터는 일절 건드리지 않으며 안전한 임시 캐시만 처리합니다.

---

## 프로젝트 구조

| 경로 | 역할 |
| :--- | :--- |
| `Source/Veloce.App` | WPF UI, 뷰·뷰모델, 테마·벡터 아이콘·모션 시스템, 트레이 및 CLI |
| `Source/Veloce.Core` | 설정·프리셋 마이그레이션, 스냅샷·변경 원장, 로컬라이제이션, 업데이트 확인 |
| `Source/Veloce.GameDetection` | 멀티 런처 게임 자동 검색 및 프로세스 실행 감지 엔진 |
| `Source/Veloce.Optimization` | 게임 최적화 적용, 보호 규칙, 상태 전환 및 가역 복원 |
| `Source/Veloce.Performance` | PresentMon 연동, 프레임타임 측정, 세션 저장·비교 |
| `Source/Veloce.Hardware` | CPU/GPU/메모리 등 시스템 텔레메트리 수집 |
| `Source/Veloce.Management` | 서비스, 시작 프로그램, 예약 작업, 디블로트, 보안 관리 |
| `Source/Veloce.Cleaner` | 안전한 임시 파일·캐시 분석 및 정리 |
| `Source/Veloce.Native` | Windows 네이티브 API P/Invoke 및 저수준 래퍼 |
| `Source/Veloce.PowerBroker` | 전원 계획·코어 파킹 등 관리자 권한 전용 동반 프로세스 |
| `Tests/Veloce.Tests` | 핵심 로직, 안전 규칙, UI 모션, 업데이트 비교 단위 테스트 |

## 관련 문서

- [변경 이력 (CHANGELOG.md)](CHANGELOG.md)
- [Veloce 2.0 개발 현황 (Docs/VELOCE_2_DEVELOPMENT.md)](Docs/VELOCE_2_DEVELOPMENT.md)
- [Windows 빌드 및 패키지 가이드 (BUILD.md)](BUILD.md)
