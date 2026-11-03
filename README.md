# ⚡ Veloce (벨로체) v1.1.0

> **Windows 게이밍 & 시스템 최적화 유틸리티**
> 게임 자동 검색 · 실행 감지 · 스냅샷 기반 100% 복원 · 한국어/영어 지원

Veloce는 설치된 게임을 자동으로 찾고, 게임이 실행되면 시스템을 게이밍 상태로 전환한 뒤,
게임이 종료되면 **변경 전 상태(스냅샷)로 자동 복원**하는 Windows 상주형 유틸리티입니다.
모든 변경은 적용 전에 디스크에 기록되므로 비정상 종료 후에도 다음 실행 시 복구할 수 있습니다.

---

## 빠른 시작

```powershell
# 1. 빌드 + 테스트 + 배포본 생성 (Build\Release, Build\Standalone)
.\Scripts\Publish.ps1

# 2. 설치 (바탕화면/시작 메뉴 바로가기 생성 후 실행)
.\Installer\Install-Veloce.ps1
```

- Veloce는 전원 관리, 서비스, 시스템 레지스트리를 변경하므로 **관리자 권한으로 실행**됩니다 (UAC 확인 창 표시).
- 창을 닫으면 **시스템 트레이**에서 계속 실행되며 게임을 감시합니다. 완전 종료는 트레이 아이콘 메뉴의 **종료**를 사용하세요.
  종료 시 활성화된 부스트는 자동으로 복원됩니다.
- 설정 → **Windows 시작 시 자동 실행**을 켜면 작업 스케줄러에 로그온 작업이 등록되어 트레이에서 자동 시작됩니다.

자세한 빌드 방법은 [BUILD.md](BUILD.md), 개발 환경은 [Docs/DEVELOPMENT_SETUP.md](Docs/DEVELOPMENT_SETUP.md)를 참고하세요.

---

## 주요 기능

| 영역 | 내용 |
| :--- | :--- |
| **게임 자동 검색** | Steam(`libraryfolders.vdf`, `appmanifest_*.acf`), Epic(`.item` 매니페스트), Riot(VALORANT · LoL, 제품 메타데이터), Nexon, Battle.net, EA 설치 게임을 모든 고정 드라이브에서 검색. 중복 병합 시 사용자 설정(자동 부스트 등) 보존 |
| **게임 실행 감지** | 등록된 게임 프로세스를 감시하여 자동 부스트 / 종료 시 자동 복원. 런처 스텁·보호된(안티치트) 프로세스도 감지 |
| **부스트 엔진** | 전원 관리 옵션(고성능), 게임 프로세스 우선순위, Windows 게임 모드, 멀티미디어 응답성(`SystemResponsiveness`), CPU 코어 파킹 해제, 타이머 해상도 0.5ms |
| **안전 정리** | 사용자 임시 파일, Windows 임시 파일, GPU 셰이더 캐시, 휴지통 (사용 중이거나 1시간 이내 파일은 보존, 심볼릭 링크 미추적) |
| **시스템 관리** | 기본 앱(AppX) 제거, Windows 서비스 시작/중지, 시작 프로그램 켜기/끄기, 보안·그리드 모듈 탐지 및 공식 제거 프로그램 실행 |
| **스냅샷 & 복원** | 모든 변경의 BEFORE/TARGET/ACTUAL 기록, 개별/전체 복원, 크래시 복구 배너 |
| **모니터링** | CPU / RAM / GPU 실시간 사용률 |
| **인터페이스** | 한국어(기본)·영어 실시간 전환, 다크/라이트/시스템 테마, 트레이 알림 |

### 부스트 프로필 정책

| 프로필 | 적용 대상 |
| :--- | :--- |
| Safe | 위험도 Safe 최적화만 (전원 관리, 우선순위, 게임 모드) |
| Balanced | Safe + Advanced (멀티미디어 응답성, 코어 파킹) |
| Gaming (기본) / Aggressive / Experimental | 모든 최적화 (타이머 해상도 포함) |

각 최적화는 **설정 → 최적화 엔진 옵션**에서 개별적으로 끌 수 있습니다.

---

## 안전 설계

$$\text{SAFETY} > \text{REVERSIBILITY} > \text{STABILITY} > \text{CORRECTNESS} > \text{PERFORMANCE}$$

1. **가역성**: 모든 변경 전 스냅샷을 디스크에 먼저 저장하고(원자적 쓰기), 변경 후 실제 값을 다시 조회하여 검증합니다.
2. **실패 시 롤백**: 하나의 최적화라도 실패하면 이미 적용된 변경을 즉시 되돌립니다.
   권한 부족처럼 *아무것도 변경되지 않은* 경우는 건너뜀(Skipped)으로 처리하여 나머지 최적화를 계속 적용합니다.
3. **크래시 복구**: 복원되지 않은 세션은 다음 실행 시 배너로 안내되며 한 번의 클릭으로 복원됩니다.
4. **사용자 데이터 보호**: 문서·다운로드·사진·게임 세이브는 건드리지 않습니다. BCD/HPET 등 부팅 설정은 조회만 합니다.

---

## 데이터 위치

`%LOCALAPPDATA%\Veloce\`

| 경로 | 내용 |
| :--- | :--- |
| `config.json` | 환경 설정 |
| `games.json` | 게임 프로필 |
| `Snapshots\*.json` | 스냅샷 (복원 완료된 기록은 최근 50개만 유지) |
| `Logs\veloce_YYYYMMDD.log` | 감사 로그 (14일 보관), `crash.log` |

---

## 프로젝트 구조

```
Source/
  Veloce.App            WPF UI, 트레이, ViewModel
  Veloce.Core           설정, 로깅, 스냅샷, 상태 머신, 지역화
  Veloce.Optimization   부스트 엔진 및 최적화 모듈
  Veloce.GameDetection  게임 검색(런처 스캐너)과 실행 감지
  Veloce.Cleaner        임시 파일/캐시 정리
  Veloce.Management     AppX, 서비스, 시작 프로그램, 보안 모듈, 자동 시작
  Veloce.Hardware       CPU/RAM/GPU 텔레메트리
  Veloce.Native         Win32 P/Invoke
Tests/Veloce.Tests      xUnit 단위·통합 테스트
Installer/              설치/제거 스크립트
Scripts/Publish.ps1     빌드·테스트·배포 스크립트
```

> 일부 통합 테스트는 실제 시스템 설정(전원 관리 옵션, 프로세스 우선순위)을 변경했다가 복원합니다. Windows에서 관리자 권한 터미널로 실행하세요.
