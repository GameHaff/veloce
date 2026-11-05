# Veloce 원클릭 업데이트: 최신 코드 받기 -> 빌드/테스트/exe 생성 -> 새 exe 실행
# 저장소 루트의 Veloce-Update.cmd 를 더블클릭하면 이 스크립트가 관리자 권한으로 실행된다.
#   -SkipPull : git pull 을 건너뛴다
#   -NoLaunch : exe 를 만든 뒤 실행하지 않는다
[CmdletBinding()]
param(
    [switch]$SkipPull,
    [switch]$NoLaunch
)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path

function Exit-WithPause([int]$code) {
    Write-Host ""
    Read-Host "Enter 키를 누르면 창이 닫힙니다" | Out-Null
    exit $code
}

# 1. 관리자 권한 (테스트와 앱 실행에 필요)
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $argList = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"")
    if ($SkipPull) { $argList += "-SkipPull" }
    if ($NoLaunch) { $argList += "-NoLaunch" }
    try {
        Start-Process powershell.exe -Verb RunAs -ArgumentList $argList
    }
    catch {
        Write-Host "관리자 권한이 필요합니다. 권한 확인 창에서 '예'를 눌러 주세요." -ForegroundColor Red
        Exit-WithPause 1
    }
    exit 0
}

Set-Location $root
Write-Host "Veloce 업데이트 ($root)" -ForegroundColor Green

# 2. 최신 코드 받기
if ($SkipPull) {
    Write-Host "[1/4] 최신 코드 받기: 건너뜀 (-SkipPull)" -ForegroundColor Yellow
}
elseif (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    Write-Host "[1/4] git 이 없어 최신 코드 받기를 건너뜁니다." -ForegroundColor Yellow
}
else {
    $branch = (git rev-parse --abbrev-ref HEAD).Trim()
    $dirty = git status --porcelain --untracked-files=no
    if ($dirty) {
        Write-Host "[1/4] 커밋하지 않은 변경이 있어 최신 코드 받기를 건너뜁니다. 지금 코드로 계속합니다." -ForegroundColor Yellow
    }
    else {
        Write-Host "[1/4] 최신 코드 받기 ($branch)..." -ForegroundColor Cyan
        git pull --ff-only
        if ($LASTEXITCODE -ne 0) {
            Write-Host "      최신 코드를 받지 못했습니다. 지금 코드로 계속합니다." -ForegroundColor Yellow
        }
    }
    Write-Host ("      현재 커밋: " + (git log --oneline -1))
}

# 3. 실행 중인 Veloce 확인
# 강제로 끄지 않는다: 부스트 중에 프로세스를 죽이면 전원 관리 옵션이 원래대로 복원되지 않는다.
Write-Host "[2/4] 실행 중인 Veloce 확인..." -ForegroundColor Cyan
while (Get-Process -Name Veloce -ErrorAction SilentlyContinue) {
    Write-Host "      Veloce 가 실행 중입니다. 트레이 아이콘 오른쪽 클릭 -> '종료' 로 끈 뒤 Enter 를 누르세요." -ForegroundColor Yellow
    Read-Host | Out-Null
}

# 4. 빌드 + 테스트 + exe 생성
Write-Host "[3/4] 빌드, 테스트, exe 생성 (Scripts\Publish.ps1)..." -ForegroundColor Cyan
try {
    & (Join-Path $root "Scripts\Publish.ps1")
}
catch {
    Write-Host ""
    Write-Host "실패: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "위의 출력에서 원인을 확인하세요. 새 exe 는 만들어지지 않았습니다." -ForegroundColor Red
    Exit-WithPause 1
}

$exe = Join-Path $root "Build\Standalone\Veloce.exe"
if (-not (Test-Path $exe)) {
    Write-Host "exe 를 찾을 수 없습니다: $exe" -ForegroundColor Red
    Exit-WithPause 1
}
$info = Get-Item $exe
Write-Host ("      exe: {0} ({1:N1} MB, {2:yyyy-MM-dd HH:mm})" -f $info.FullName, ($info.Length / 1MB), $info.LastWriteTime) -ForegroundColor Green

# 5. 새 exe 실행
if ($NoLaunch) {
    Write-Host "[4/4] exe 실행: 건너뜀 (-NoLaunch)" -ForegroundColor Yellow
    Exit-WithPause 0
}
Write-Host "[4/4] 새 Veloce 실행..." -ForegroundColor Cyan
Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe)
Write-Host "완료. 이 창은 5초 뒤 닫힙니다." -ForegroundColor Green
Start-Sleep -Seconds 5
