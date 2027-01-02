# Veloce 멀티 컴퓨터 개발 환경 가이드 (Development Setup & Workflow)

이 문서는 데스크톱 PC와 노트북 등 **2대 이상의 Windows PC 환경**에서 GitHub 중앙 저장소를 기준으로 Veloce 프로젝트를 안전하고 효율적으로 개발하기 위한 표준 환경 구성 및 Git 협업/동기화 가이드입니다.

---

## 1. 사전 요구사항 및 개발 도구 설치

모든 예제 명령어는 **Windows PowerShell (관리자 권한 권장)** 기준입니다.

### 1) 필수 요구 사양
* **운영체제**: Windows 10 (21H2 이상) 또는 Windows 11 (x64 권장)
* **.NET SDK**: **Microsoft .NET 10.0 SDK (10.0.100 이상, `global.json` 기준)**
* **Git**: Windows용 Git (Git for Windows 2.40+)
* **GitHub CLI (권장)**: 브라우저 및 토큰 자동 인증 지원

### 2) 원클릭 도구 설치 (winget)
새로운 PC에서 터미널을 열고 다음 명령어를 실행하여 필요한 도구를 즉시 설치할 수 있습니다:

```powershell
# .NET 10 SDK 설치
winget install --id Microsoft.DotNet.SDK.10 -e --silent --accept-source-agreements --accept-package-agreements

# Git for Windows 설치
winget install --id Git.Git -e --silent --accept-source-agreements --accept-package-agreements

# GitHub CLI 설치 (간편 인증용)
winget install --id GitHub.cli -e --silent --accept-source-agreements --accept-package-agreements
```

> **참고**: 도구 설치 후 열려 있는 PowerShell 터미널을 재시작하여 환경 변수(`PATH`)를 갱신해 주십시오.

### 3) GitHub 계정 인증 연동
```powershell
# GitHub CLI를 통한 간편 기기/웹 로그인
gh auth login --web -h github.com -p https

# Git Credential Helper 설정 (gh 토큰 자동 공유)
gh auth setup-git
```

---

## 2. 프로젝트 내려받기 및 열기

```powershell
# 1. 작업 디렉터리로 이동 (예: 바탕 화면)
cd $HOME\Desktop

# 2. 저장소 복제 (Clone)
git clone https://github.com/GameHaff/veloce.git

# 3. 프로젝트 디렉터리 이동
cd veloce
```

* **IDE 권장 사항**:
  * **Visual Studio 2022** (17.14 이상 / .NET 10 지원 버전, '.NET 데스크톱 개발' 워크로드)
  * **JetBrains Rider** (.NET 10 지원 최신 버전)
  * **Visual Studio Code** (C# Dev Kit 확장 설치)

---

## 3. 솔루션 빌드, 테스트 및 실행

### 1) 종속성 패키지 복원 (Restore)
```powershell
dotnet restore Veloce.sln
```

### 2) 솔루션 빌드 (Build)
```powershell
# Debug 빌드
dotnet build Veloce.sln

# Release 빌드
dotnet build Veloce.sln -c Release
```

### 3) 단위 및 통합 테스트 실행 (Test)
```powershell
# 단위 테스트 스위트 실행
dotnet test Tests/Veloce.Tests/Veloce.Tests.csproj -c Release
```
> 단위 테스트 실행 시 `TestEnvironmentBootstrap`이 `VELOCE_DATA_DIR`과 `Logger` 출력을 프로세스 전용 임시 디렉터리로 자동 격리하므로, 실제 `%LOCALAPPDATA%\Veloce`(설정·게임 목록·로그)를 오염시키지 않습니다.  
> 수동 동의 정책 기준의 Windows 실기 2단계 검증(수동 감지 / 수동 Boost·복원)과 PresentMon 미수행 판정 기준은 [Veloce 2.0 개발 현황](VELOCE_2_DEVELOPMENT.md#windows-실기-qa-검증-절차-수동-동의-정책-기준)을 참고하십시오.

### 4) 로컬 디버그 실행 (Run)
```powershell
dotnet run --project Source/Veloce.App/Veloce.App.csproj
```

### 5) 릴리스 배포 패키징 (Publish + PowerBroker 번들)
`Veloce.exe`는 시작 시 관리자 권한(`requireAdministrator`)을 요청해 PresentMon 측정과 시스템 최적화 시 추가 UAC 팝업 없이 즉시 동작합니다. 호환성 및 화이트리스트 보호 규칙 유지를 위해 배포 시 같은 폴더의 `Veloce.PowerBroker.exe`를 함께 패키징해야 합니다.

```powershell
# [A] 런타임 종속형 경량 릴리스 빌드
dotnet publish Source/Veloce.App/Veloce.App.csproj -c Release -r win-x64 --self-contained false -o Build/Release
dotnet publish Source/Veloce.PowerBroker/Veloce.PowerBroker.csproj -c Release -r win-x64 --self-contained false -o Build/Release

# [B] .NET 10 런타임 내장형 포터블 ZIP 번들 생성 (Build/Standalone)
dotnet publish Source/Veloce.App/Veloce.App.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o Build/Standalone
dotnet publish Source/Veloce.PowerBroker/Veloce.PowerBroker.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o Build/Broker
Copy-Item Build/Broker/Veloce.PowerBroker.exe Build/Standalone/Veloce.PowerBroker.exe -Force
Remove-Item Build/Standalone/Veloce.PowerBroker.dll, Build/Standalone/Veloce.PowerBroker.deps.json, Build/Standalone/Veloce.PowerBroker.runtimeconfig.json -ErrorAction SilentlyContinue
```

---

## 4. 멀티 컴퓨터(PC ↔ 노트북) 작업 순서

데스크톱 PC와 노트북을 번갈아가며 작업할 때 **코드 충돌 및 덮어쓰기 사고를 원천 방지**하기 위한 표준 절차입니다. (`main` 또는 Veloce 2.0 개발 브랜치 `development/veloce-2.0` 기준)

### [컴퓨터 A] 작업 시작 전 (항상 최신 코드 수신)
작업을 시작하기 전, 다른 컴퓨터에서 올린 최신 변경 사항이 있는지 확인하고 로컬에 반영합니다.
```powershell
# 1. 개발 브랜치로 전환 및 최신 커밋 가져오기
git switch development/veloce-2.0
git pull origin development/veloce-2.0
```

### [컴퓨터 A] 작업 중 및 작업 완료 후 (원격 반영)
작업이 완료되면 필요한 소스 코드만 선별하여 의미 있는 커밋 메시지와 함께 push합니다.
```powershell
# 1. 작업 상태 확인 (불필요한 파일이나 산출물이 없는지 검토)
git status

# 2. 작업 파일 스테이징
git add Source/ Tests/ Docs/

# 3. 커밋
git commit -m "feat: implement game auto-boost scheduler"

# 4. 원격 저장소 푸시
git push origin development/veloce-2.0
```

### [컴퓨터 B] 이어서 작업 시작
컴퓨터 A에서 푸시한 후, 컴퓨터 B(예: 노트북)를 켰을 때:
```powershell
# 1. 컴퓨터 B에서 최신 코드 받기
git pull origin development/veloce-2.0

# 2. 변경된 종속성이 있다면 복원 및 빌드
dotnet restore Veloce.sln
dotnet build Veloce.sln -c Release
```

---

## 5. 브랜치 기반 안전한 Git 워크플로우 (권장)

여러 컴퓨터에서 동시에 작업하거나 대규모 기능을 추가할 때는 기본 브랜치에 직접 커밋하기보다 **기능 브랜치(Feature Branch)**와 Pull Request를 활용하는 것이 훨씬 안전합니다.

### 1) 새 기능/수정 작업 시작 (PC 1)
```powershell
git switch development/veloce-2.0
git pull origin development/veloce-2.0
git switch -c feature/작업이름
```

### 2) 작업 후 원격에 브랜치 푸시 (PC 1)
```powershell
git add Source/ Tests/ Docs/
git commit -m "feat: add memory optimizer threshold config"
git push -u origin feature/작업이름
```

### 3) 다른 컴퓨터에서 해당 브랜치 이어받기 (PC 2)
```powershell
git fetch origin
git switch feature/작업이름
git pull origin feature/작업이름
```

### 4) PR 검증 후 병합 및 정리
GitHub Pull Request에서 `Windows build and tests` CI 통과를 확인한 뒤 대상 브랜치로 병합합니다.
```powershell
# 로컬 및 원격 작업 브랜치 정리 (선택)
git branch -d feature/작업이름
git push origin --delete feature/작업이름
```

---

## 6. 주의 사항 및 베스트 프랙티스

1. **절대 금지 명령어**:
   * `git reset --hard` (커밋되지 않은 로컬 작업 내용이 영구 소실될 수 있음)
   * `git clean -fd` (사전 확인 없이 untracked 파일을 무단 삭제함)
   * `git push --force` (다른 컴퓨터의 커밋 내역을 덮어써서 유실시킴)

2. **빌드 산출물 Git 추적 방지**:
   * `bin/`, `obj/`, `Build/`, `Publish/`, `TestResults/`, `.vs/`, `*.user`, `*.suo` 등은 `.gitignore`에 의해 자동으로 차단됩니다.
   * 실수로 `git add .`을 실행하기 전에 항상 `git status`로 스테이징 대상을 검토하십시오.

3. **환경 종속적 하드코딩 지양**:
   * 파일 경로는 `C:\Users\PC\...`와 같이 특정 컴퓨터 계정의 절대 경로를 하드코딩하지 말고, `AppContext.BaseDirectory` 또는 상대 경로(`Path.Combine(...)`)를 사용하십시오.
---

## 7. 수동 동기화 워처 참고 ([Scripts/git-watch-sync.ps1](../Scripts/git-watch-sync.ps1))

저장소에 포함된 [`Scripts/git-watch-sync.ps1`](../Scripts/git-watch-sync.ps1) 스크립트는 로컬 개인 PC 1대에서 임시 실시간 백업 용도로만 사용할 수 있으며, 여러 PC나 자동화 에이전트·CI 환경에서는 절대 병행 실행하지 마십시오.

### 1) 동작 개요
```powershell
# 개인 단일 PC 환경에서 필요 시에만 수동 실행
.\Scripts\git-watch-sync.ps1
```

* 2초 주기로 `git status --porcelain` 감시 후 디바운스(`2초`), 자동 커밋 및 푸시 수행
* `Scripts/git-watch-sync.log` 기록 및 `Global\VeloceGitWatchSync_Mutex` 중복 실행 방지

### 2) ⚠️ 주의사항
* **동시 실행 금지**: 2대 이상의 PC 또는 CI/PR 작업 브랜치에서 이 스크립트를 실행하면 원격 충돌(`rebase`/푸시 충돌) 및 의도치 않은 중간 커밋이 발생합니다.
* **권장 워크플로우**: 일반적인 개발에서는 5장의 기능 브랜치 + PR + `Windows build and tests` CI 흐름을 사용하십시오.
