# Veloce 멀티 컴퓨터 개발 환경 가이드 (Development Setup & Workflow)

이 문서는 데스크톱 PC와 노트북 등 **2대 이상의 Windows PC 환경**에서 GitHub 중앙 저장소를 기준으로 Veloce 프로젝트를 안전하고 효율적으로 개발하기 위한 표준 환경 구성 및 Git 협업/동기화 가이드입니다.

---

## 1. 사전 요구사항 및 개발 도구 설치

모든 예제 명령어는 **Windows PowerShell (관리자 권한 권장)** 기준입니다.

### 1) 필수 요구 사양
* **운영체제**: Windows 10 (21H2 이상) 또는 Windows 11 (x64 권장)
* **.NET SDK**: **Microsoft .NET 8.0 SDK (8.0.400 이상)**
* **Git**: Windows용 Git (Git for Windows 2.40+)
* **GitHub CLI (권장)**: 브라우저 및 토큰 자동 인증 지원

### 2) 원클릭 도구 설치 (winget)
새로운 PC에서 터미널을 열고 다음 명령어를 실행하여 필요한 도구를 즉시 설치할 수 있습니다:

```powershell
# .NET 8.0 SDK 설치
winget install --id Microsoft.DotNet.SDK.8 -e --silent --accept-source-agreements --accept-package-agreements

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
  * **Visual Studio 2022** (17.8 이상, '.NET 데스크톱 개발' 워크로드)
  * **JetBrains Rider** (2023.3 이상)
  * **Visual Studio Code** (C# Dev Kit 확장 설치)

---

## 3. 솔루션 빌드, 테스트 및 실행

### 1) 종속성 패키지 복원 (Restore)
```powershell
dotnet restore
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
dotnet test Tests/Veloce.Tests
```

### 4) 로컬 디버그 실행 (Run)
```powershell
dotnet run --project Source/Veloce.App/Veloce.App.csproj
```

### 5) 릴리스 배포 패키징 (Publish)
```powershell
# [A] 런타임 종속형 경량 릴리스 빌드 (~150 KB)
dotnet publish Source/Veloce.App/Veloce.App.csproj -c Release -r win-x64 --self-contained false -o Build/Release

# [B] .NET 8 런타임 내장형 무설치 단일 포터블 EXE (~150 MB)
dotnet publish Source/Veloce.App/Veloce.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o Build/Standalone
```

---

## 4. 멀티 컴퓨터(PC ↔ 노트북) 및 Codex 작업 순서

### [컴퓨터 A] 작업 시작 전
현재 브랜치, 로컬 작업과 원격 이력을 먼저 확인합니다. fetch는 원격 추적 정보만 갱신하며 working tree를 병합하지 않습니다.
```powershell
git status
git diff
git diff --cached
git branch -vv
git fetch origin
git log --oneline --left-right HEAD...origin/main
```

로컬 변경이 있으면 출처를 확인하고 보존합니다. 자동 stash, rebase, 변경 폐기를 하지 않습니다. 양쪽에 고유 커밋이 있으면 diff를 비교하고 수동 병합한 뒤 다시 검증합니다.

working tree가 깨끗하고 `main`에서 원격 변경을 fast-forward로 받을 수 있을 때만 실행합니다.
```powershell
git switch main
git merge --ff-only origin/main
```

### [컴퓨터 A] 작업 완료 후
관련 코드 조사 → 최소 범위 수정 → 관련 regression test → Release build → 전체 test → diff 검토 순서로 진행합니다.
```powershell
dotnet restore Veloce.sln
dotnet build Veloce.sln -c Release --no-restore
dotnet test Veloce.sln -c Release --no-build
git diff --check
git diff
git diff --cached
git status --short
```

PowerShell에서 위 명령들은 이전 명령의 실패만으로 자동 중단되지 않습니다. 각 종료 코드를 확인하고 실패를 해결하기 전에는 다음 검증 단계나 commit/push로 넘어가지 않습니다. 기존 opt-in/Skip 테스트 수는 결과에 별도로 보고하며, 통과를 위해 테스트를 새로 건너뛰거나 assertion을 약화하지 않습니다.

성공한 경우에만 필요한 파일을 **정확한 경로로** 선택하여 커밋합니다. 아래 파일명과 메시지는 이번 workflow 변경의 예시이며 작업에 맞게 바꿉니다.
```powershell
git add -- Docs/DEVELOPMENT_SETUP.md Scripts/git-watch-sync.ps1
git diff --cached --check
git diff --cached
git commit -m "fix: use a validated Codex Git workflow"
git fetch origin
git branch -vv
```

현재 브랜치의 원격 대상과 새 커밋을 다시 비교한 후 `git push origin HEAD`로 현재 브랜치를 푸시합니다. 원격이 앞서거나 분기되었으면 먼저 수동 병합하고 Release build와 전체 test를 다시 실행합니다. push가 거절되면 force push하지 않습니다.

build/test 실패, 충돌 또는 출처 불명의 변경이 남으면 commit/push하지 않고 작업을 보존한 채 원인을 보고합니다. `git add .`, `git add -A`나 폴더 전체 스테이징으로 사용자 변경·생성물을 함께 커밋하지 않습니다.

### [컴퓨터 B] 이어서 작업 시작
위와 동일하게 `git status`, staged/unstaged diff, `git fetch origin`을 먼저 확인합니다. 깨끗한 `main`에서만 `git merge --ff-only origin/main`을 실행하고, 종속성 복원과 Release build를 수행합니다. 기능 브랜치에서 이어갈 경우 아래 절차를 따릅니다.

### 클라우드 작업을 로컬로 이어받을 때
클라우드 패치의 기준 커밋과 현재 로컬 HEAD, `origin/main`, staged/unstaged 변경을 비교합니다. 결과 적용에서 건너뛴 파일은 완료로 취급하지 않습니다. 파일이 로컬에 없거나 패치의 문맥과 다르면 원격 최신 파일과 로컬 변경을 함께 조사해 의도만 수동 병합합니다. 병합 전후 diff를 확인하고 기존 변경 손실이 없는지 검증한 뒤 Release build와 전체 test를 실행합니다.

---

## 5. 브랜치 기반 안전한 Git 워크플로우 (권장)

여러 PC 또는 Codex 작업을 병행할 때는 작업별 브랜치나 별도 worktree를 사용합니다. 브랜치 전환 전에 반드시 현재 로컬 변경을 확인하고 보존합니다.

### 1) 새 기능/수정 작업 시작 (PC 1)
깨끗한 working tree에서 원격과 분기되지 않았음을 확인한 경우:
```powershell
git fetch origin
git switch main
git merge --ff-only origin/main
git switch -c feature/작업이름
```

### 2) 검증 후 작업 브랜치 푸시 (PC 1)
4절의 관련 테스트·Release build·전체 test·diff 검토를 마치고 필요한 파일만 명시적으로 stage/commit합니다.
```powershell
git fetch origin
git push -u origin feature/작업이름
```

### 3) 다른 컴퓨터에서 해당 브랜치 이어받기 (PC 2)
로컬 변경이 없고 해당 원격 브랜치를 확인한 경우:
```powershell
git fetch origin
git switch feature/작업이름
git merge --ff-only origin/feature/작업이름
```

### 4) 작업 완료 후 메인 브랜치 병합
깨끗한 working tree에서 원격 최신 상태를 확인하고 검토된 작업 브랜치를 병합합니다.
```powershell
git fetch origin
git switch main
git merge --ff-only origin/main
git merge --no-commit --no-ff feature/작업이름
```

충돌이 있으면 기존 변경을 보존하며 수동 해결합니다. **병합 결과에서** 4절의 Release build·전체 test·staged/unstaged diff 검토를 다시 수행합니다. 모두 성공한 뒤 병합을 commit하고, 원격 변경이 없음을 재확인한 후 `git push origin main`을 실행합니다.

로컬 및 원격 작업 브랜치는 push와 병합 완료를 확인한 후에만 선택적으로 정리합니다.
```powershell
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
   * `bin/`, `obj/`, `Publish/`, `TestResults/`, `.vs/`, `*.user`, `*.suo` 등은 `.gitignore`에 의해 자동으로 차단됩니다.
   * 실수로 `git add .`을 실행하기 전에 항상 `git status`로 스테이징 대상을 검토하십시오.

3. **환경 종속적 하드코딩 지양**:
   * 파일 경로는 `C:\Users\PC\...`와 같이 특정 컴퓨터 계정의 절대 경로를 하드코딩하지 말고, `AppContext.BaseDirectory` 또는 상대 경로(`Path.Combine(...)`)를 사용하십시오.
---

## 7. Legacy 변경 감지 워처 (선택적/비권장)

[`Scripts/git-watch-sync.ps1`](../Scripts/git-watch-sync.ps1)은 과거에 2초 디바운스 후 `pull --rebase`, `git add -A`, commit, `origin/main` push까지 수행했습니다. 이 방식은 편집 중인 중간 상태나 테스트 전 코드를 commit/push하고, 생성물까지 stage하며, 여러 PC의 watcher가 충돌할 수 있으므로 **Codex의 기본 개발 방식으로 사용하지 않습니다**.

현재 스크립트는 안전을 위해 **변경 감지만 수행**합니다. pull, stage, commit, push 또는 working tree 변경을 하지 않습니다. 일반 작업에서는 위의 검증 기반 workflow를 사용하십시오.

### 1) 실행 방법 (PowerShell)
```powershell
# 현재 저장소의 상태를 한 번 확인
.\Scripts\git-watch-sync.ps1 -Once

# 지정 저장소를 계속 감시 (Ctrl+C로 종료)
.\Scripts\git-watch-sync.ps1 -RepoPath "C:\Work\veloce" -IntervalSeconds 2
```

* **현재 동작 방식**:
  1. 기본 경로는 스크립트의 상위 저장소이며, `-RepoPath`로 다른 경로를 지정할 수 있음
  2. 즉시 상태를 확인하고 이후 지정 간격(1~86400초)으로 staged/unstaged/untracked 목록을 확인
  3. 상태 목록이 바뀔 때만 콘솔에 출력 (`git status` 기반이므로 같은 파일 내부의 모든 편집을 알리는 도구는 아님)
  4. `git --no-optional-locks`로 index 갱신도 방지하며, 로그 파일·Git 이력·working tree·호출자의 작업 경로를 변경하지 않음
  5. 경로/Git 오류 시 중단하며 `-Once`는 한 번 확인한 뒤 종료

### 2) 이전 자동화 스크립트 주의사항

파일을 수정해도 이미 실행 중인 구버전 watcher 프로세스는 바뀌지 않습니다. 기존 watcher를 종료하고, 작업 스케줄러/시작프로그램 등에 등록된 자동 실행도 확인하십시오.

`Scripts/git-autosync.ps1`도 검증 없이 `git add -A`, commit, push를 수행하는 legacy 도구이므로 일상 개발이나 Codex 세션에서는 실행하지 않습니다. 별도 PC로 이동할 때는 watcher 대신 모든 변경을 검증·push한 뒤, 새 PC에서 `git status`와 `git fetch origin`부터 시작합니다.
