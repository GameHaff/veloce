# Veloce 원클릭 업데이트 + 검사
# 저장소 루트의 Veloce-Update.cmd 를 더블클릭하면 관리자 권한으로 실행된다.
#   1. 최신 코드 받기 (git pull)
#   2. 실행 중인 Veloce 종료 안내
#   3. 검사 전 상태 기록 (전원 관리 옵션, %LOCALAPPDATA%\Veloce)
#   4. 빌드 + 테스트 + exe 생성 (Scripts\Publish.ps1)
#   5. 테스트 후 상태 비교 (전원 관리 옵션 변화, 테스트 격리)
#   6. 새 exe 실행 검사 (창 표시, 응답, 사이드바 12개 화면 자동 전환)
#   7. 로그 검사 (이번 실행의 ERROR/WARNING, crash.log 변경)
#   8. 결과 보고서 저장 (Build\verify\<시각>\report.txt) + 직접 확인할 항목 안내
# 옵션:
#   -SkipPull : git pull 을 건너뛴다
#   -NoLaunch : exe 를 만든 뒤 실행 검사를 하지 않는다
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

# ---------------------------------------------------------------- 관리자 권한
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
$startTime = Get-Date
$verifyDir = Join-Path $root ("Build\verify\" + $startTime.ToString("yyyyMMdd_HHmmss"))
New-Item -ItemType Directory -Force -Path $verifyDir | Out-Null
$dataDir = Join-Path $env:LOCALAPPDATA "Veloce"
$logDir = Join-Path $dataDir "Logs"

# ---------------------------------------------------------------- 결과 기록
$results = New-Object System.Collections.Generic.List[object]
function Add-Result([string]$item, [string]$status, [string]$detail) {
    $results.Add([pscustomobject]@{ Item = $item; Status = $status; Detail = $detail })
    $color = switch ($status) { "통과" { "Green" } "경고" { "Yellow" } "실패" { "Red" } default { "Gray" } }
    Write-Host ("      [{0}] {1}: {2}" -f $status, $item, $detail) -ForegroundColor $color
}

function Save-PowerState([string]$label) {
    $dir = Join-Path $verifyDir "power_$label"
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    powercfg /getactivescheme | Out-File (Join-Path $dir "active.txt") -Encoding utf8
    powercfg /list | Out-File (Join-Path $dir "list.txt") -Encoding utf8
    powercfg /query | Out-File (Join-Path $dir "query.txt") -Encoding utf8
    return $dir
}

function Compare-PowerState([string]$before, [string]$after) {
    $diffs = 0
    foreach ($name in "active.txt", "list.txt", "query.txt") {
        $a = Get-Content (Join-Path $before $name)
        $b = Get-Content (Join-Path $after $name)
        $d = Compare-Object $a $b
        if ($d) { $diffs += @($d).Count }
    }
    return $diffs
}

function Get-DataSnapshot {
    if (-not (Test-Path $dataDir)) { return @{} }
    $map = @{}
    Get-ChildItem $dataDir -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object {
        $map[$_.FullName] = "{0}|{1}" -f $_.Length, $_.LastWriteTimeUtc.Ticks
    }
    return $map
}

function Get-ChangedFiles($before, $after) {
    $changed = @()
    foreach ($k in $after.Keys) { if (-not $before.ContainsKey($k) -or $before[$k] -ne $after[$k]) { $changed += $k } }
    foreach ($k in $before.Keys) { if (-not $after.ContainsKey($k)) { $changed += "$k (삭제됨)" } }
    return $changed
}

Write-Host "Veloce 업데이트 + 검사 ($root)" -ForegroundColor Green
Write-Host "결과 폴더: $verifyDir"

# ---------------------------------------------------------------- 1. 최신 코드
Write-Host "[1/8] 최신 코드 받기..." -ForegroundColor Cyan
$commit = ""
if ($SkipPull) {
    Add-Result "최신 코드 받기" "건너뜀" "-SkipPull"
}
elseif (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    Add-Result "최신 코드 받기" "경고" "git 이 없어 건너뜀"
}
else {
    $dirty = git status --porcelain --untracked-files=no
    if ($dirty) {
        Add-Result "최신 코드 받기" "경고" "커밋하지 않은 변경이 있어 건너뜀. 지금 코드로 계속"
    }
    else {
        git pull --ff-only
        if ($LASTEXITCODE -ne 0) { Add-Result "최신 코드 받기" "경고" "실패. 지금 코드로 계속" }
        else { Add-Result "최신 코드 받기" "통과" "git pull 완료" }
    }
}
if (Get-Command git -ErrorAction SilentlyContinue) {
    $commit = "{0} ({1})" -f (git log --oneline -1), (git rev-parse --abbrev-ref HEAD)
}

# ---------------------------------------------------------------- 2. 실행 중인 앱
# 강제로 끄지 않는다: 부스트 중에 프로세스를 죽이면 전원 관리 옵션이 원래대로 복원되지 않는다.
Write-Host "[2/8] 실행 중인 Veloce 확인..." -ForegroundColor Cyan
while (Get-Process -Name Veloce -ErrorAction SilentlyContinue) {
    Write-Host "      Veloce 가 실행 중입니다. 트레이 아이콘 오른쪽 클릭 -> '종료' 로 끈 뒤 Enter 를 누르세요." -ForegroundColor Yellow
    Read-Host | Out-Null
}

# ---------------------------------------------------------------- 3. 검사 전 상태
Write-Host "[3/8] 검사 전 상태 기록..." -ForegroundColor Cyan
$powerBefore = Save-PowerState "before"
$dataBefore = Get-DataSnapshot
$crashLog = Join-Path $logDir "crash.log"
$crashBefore = if (Test-Path $crashLog) { (Get-FileHash $crashLog).Hash } else { "" }
$os = Get-CimInstance Win32_OperatingSystem
$dotnetVersion = try { (dotnet --version) } catch { "알 수 없음" }
Write-Host ("      {0} (Build {1}), .NET SDK {2}" -f $os.Caption, $os.BuildNumber, $dotnetVersion)

# ---------------------------------------------------------------- 4. 빌드 + 테스트 + exe
Write-Host "[4/8] 빌드, 테스트, exe 생성 (Scripts\Publish.ps1)..." -ForegroundColor Cyan
$publishLog = Join-Path $verifyDir "publish.log"
$publishFailed = $false
try {
    & (Join-Path $root "Scripts\Publish.ps1") | Tee-Object -FilePath $publishLog
}
catch {
    $publishFailed = $true
    Add-Result "빌드/테스트/exe 생성" "실패" $_.Exception.Message
}

$out = if (Test-Path $publishLog) { Get-Content $publishLog -Raw } else { "" }
# dotnet prints its summaries in the Windows display language; read both English and Korean.
#   build: "0 Warning(s)" / "경고 0개",  tests: "Failed: 0, Passed: 161, Skipped: 14, Total: 175"
#   / "실패: 0, 통과: 161, 건너뜀: 14, 전체: 175"
function Get-MaxCount([string]$text, [string[]]$patterns) {
    $values = @()
    foreach ($pattern in $patterns) {
        foreach ($m in [regex]::Matches($text, $pattern)) { $values += [int]$m.Groups[1].Value }
    }
    if ($values.Count -eq 0) { return $null }
    return ($values | Measure-Object -Maximum).Maximum
}
$warnMax = Get-MaxCount $out @('(\d+) Warning\(s\)', '경고\s*(\d+)\s*개')
$errMax = Get-MaxCount $out @('(\d+) Error\(s\)', '오류\s*(\d+)\s*개')
if ($warnMax -ne $null -or $errMax -ne $null) {
    if ($warnMax -eq $null) { $warnMax = 0 }
    if ($errMax -eq $null) { $errMax = 0 }
    $status = if ($errMax -gt 0) { "실패" } elseif ($warnMax -gt 0) { "경고" } else { "통과" }
    Add-Result "빌드" $status ("경고 {0}, 오류 {1}" -f $warnMax, $errMax)
}
elseif (-not $publishFailed) {
    Add-Result "빌드" "경고" "결과 줄을 찾지 못함 (publish.log 확인)"
}

$t = [regex]::Match($out, 'Failed:\s+(\d+),\s+Passed:\s+(\d+),\s+Skipped:\s+(\d+),\s+Total:\s+(\d+)')
if (-not $t.Success) {
    $t = [regex]::Match($out, '실패:\s+(\d+),\s+통과:\s+(\d+),\s+건너뜀:\s+(\d+),\s+전체:\s+(\d+)')
}
if ($t.Success) {
    $status = if ([int]$t.Groups[1].Value -gt 0) { "실패" } else { "통과" }
    Add-Result "테스트" $status ("통과 {0}, 실패 {1}, 건너뜀 {2} (전체 {3})" -f $t.Groups[2].Value, $t.Groups[1].Value, $t.Groups[3].Value, $t.Groups[4].Value)
}
elseif (-not $publishFailed) {
    Add-Result "테스트" "경고" "결과 줄을 찾지 못함 (publish.log 확인)"
}

# ---------------------------------------------------------------- 5. 테스트 후 상태
Write-Host "[5/8] 테스트 후 상태 비교..." -ForegroundColor Cyan
$powerAfterTests = Save-PowerState "after_tests"
$diff = Compare-PowerState $powerBefore $powerAfterTests
if ($diff -eq 0) { Add-Result "전원 관리 옵션 (테스트 후)" "통과" "시작 전과 차이 0줄" }
else { Add-Result "전원 관리 옵션 (테스트 후)" "실패" "시작 전과 차이 $diff 줄 ($verifyDir 의 power_* 폴더 비교)" }

$changed = @(Get-ChangedFiles $dataBefore (Get-DataSnapshot))
if ($changed.Count -eq 0) { Add-Result "테스트 격리" "통과" "%LOCALAPPDATA%\Veloce 변경 0건" }
else {
    $changed | Out-File (Join-Path $verifyDir "isolation_changes.txt") -Encoding utf8
    Add-Result "테스트 격리" "실패" ("%LOCALAPPDATA%\Veloce 변경 {0}건 (isolation_changes.txt)" -f $changed.Count)
}

if ($publishFailed) {
    Write-Host ""
    Write-Host "빌드/테스트/exe 생성이 실패해서 여기서 멈춥니다. 위 출력과 $publishLog 를 확인하세요." -ForegroundColor Red
    $results | Format-Table -AutoSize | Out-String | Out-File (Join-Path $verifyDir "report.txt") -Encoding utf8
    Exit-WithPause 1
}

# ---------------------------------------------------------------- exe 정보
$exe = Join-Path $root "Build\Standalone\Veloce.exe"
if (-not (Test-Path $exe)) {
    Add-Result "exe 생성" "실패" "찾을 수 없음: $exe"
    Exit-WithPause 1
}
$info = Get-Item $exe
$ver = $info.VersionInfo.ProductVersion
Add-Result "exe 생성" "통과" ("{0} (v{1}, {2:N1} MB, {3:yyyy-MM-dd HH:mm})" -f $info.FullName, $ver, ($info.Length / 1MB), $info.LastWriteTime)
if (-not (Test-Path (Join-Path $root "Build\Release\Veloce.exe"))) { Add-Result "경량판 exe" "경고" "Build\Release\Veloce.exe 없음" }

# ---------------------------------------------------------------- 6. 실행 검사
if ($NoLaunch) {
    Add-Result "실행 검사" "건너뜀" "-NoLaunch"
}
else {
    Write-Host "[6/8] 새 exe 실행 검사..." -ForegroundColor Cyan
    $launchTime = Get-Date
    $proc = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -PassThru

    # 창이 뜰 때까지 최대 30초
    $deadline = (Get-Date).AddSeconds(30)
    do {
        Start-Sleep -Milliseconds 500
        $proc.Refresh()
    } while (-not $proc.HasExited -and $proc.MainWindowHandle -eq [IntPtr]::Zero -and (Get-Date) -lt $deadline)

    if ($proc.HasExited) {
        Add-Result "실행" "실패" ("시작 직후 종료됨 (종료 코드 {0})" -f $proc.ExitCode)
    }
    elseif ($proc.MainWindowHandle -eq [IntPtr]::Zero) {
        Add-Result "실행" "경고" "30초 안에 창이 보이지 않음 (설정에서 '트레이로 시작'이 켜져 있으면 정상)"
    }
    else {
        $startup = ((Get-Date) - $launchTime).TotalSeconds
        Add-Result "실행" "통과" ("창 표시까지 {0:N1}초, 메모리 {1:N0} MB" -f $startup, ($proc.WorkingSet64 / 1MB))

        # 사이드바 12개 화면 자동 전환 (UI Automation, 언어와 무관한 AutomationId 사용)
        try {
            Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
            $AE = [System.Windows.Automation.AutomationElement]
            $window = $AE::FromHandle($proc.MainWindowHandle)
            $views = "Dashboard", "Boost", "Games", "Optimizer", "Cleaner", "Debloat", "Services", "Security", "Startup", "Snapshots", "Logs", "Settings"
            $failed = @()
            foreach ($v in $views) {
                $cond = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, "Nav_$v")
                $button = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
                if ($button -eq $null) { $failed += "$v(버튼 없음)"; continue }
                $pattern = $button.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
                $pattern.Select()
                Start-Sleep -Milliseconds 800
                $proc.Refresh()
                if ($proc.HasExited) { $failed += "$v(앱 종료됨)"; break }
                if (-not $proc.Responding) { $failed += "$v(응답 없음)" }
                elseif (-not $pattern.Current.IsSelected) { $failed += "$v(선택 안 됨)" }
            }
            if ($failed.Count -eq 0) { Add-Result "12개 화면 전환" "통과" "모든 화면 전환, 앱 응답 유지" }
            else { Add-Result "12개 화면 전환" "실패" ($failed -join ", ") }

            if (-not $proc.HasExited) {
                $cond = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, "Nav_Dashboard")
                $dashButton = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
                if ($dashButton -ne $null) { $dashButton.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
            }
        }
        catch {
            Add-Result "12개 화면 전환" "경고" ("자동 점검을 하지 못함: {0}" -f $_.Exception.Message)
        }

        # 10초 더 살아 있는지 (백그라운드 초기화 중 오류 확인)
        Start-Sleep -Seconds 10
        $proc.Refresh()
        if ($proc.HasExited) { Add-Result "안정성" "실패" ("실행 중 종료됨 (종료 코드 {0})" -f $proc.ExitCode) }
        else { Add-Result "안정성" "통과" "실행 후 10초 이상 유지" }
    }

    # ---------------------------------------------------------------- 7. 로그
    Write-Host "[7/8] 로그 검사..." -ForegroundColor Cyan
    $todayLog = Join-Path $logDir ("veloce_{0:yyyyMMdd}.log" -f (Get-Date))
    if (Test-Path $todayLog) {
        $since = "[{0:yyyy-MM-dd HH:mm:ss}]" -f $launchTime
        $lines = Get-Content $todayLog -Encoding UTF8 | Where-Object { $_.Length -ge 21 -and $_.Substring(0, 21) -ge $since }
        $errLines = @($lines | Where-Object { $_ -match '\] \[ERROR\] ' })
        $warnLines = @($lines | Where-Object { $_ -match '\] \[WARNING\] ' })
        ($errLines + $warnLines) | Out-File (Join-Path $verifyDir "log_issues.txt") -Encoding utf8
        $status = if ($errLines.Count -gt 0) { "실패" } elseif ($warnLines.Count -gt 0) { "경고" } else { "통과" }
        Add-Result "로그" $status ("이번 실행 {0}줄: ERROR {1}, WARNING {2}" -f @($lines).Count, $errLines.Count, $warnLines.Count)
    }
    else {
        Add-Result "로그" "경고" "오늘 로그 파일 없음: $todayLog"
    }
    $crashAfter = if (Test-Path $crashLog) { (Get-FileHash $crashLog).Hash } else { "" }
    if ($crashAfter -eq $crashBefore) { Add-Result "crash.log" "통과" "변경 없음" }
    else { Add-Result "crash.log" "실패" "이번 실행 중 기록됨: $crashLog" }

    $powerAfterApp = Save-PowerState "after_app"
    $diff = Compare-PowerState $powerBefore $powerAfterApp
    if ($diff -eq 0) { Add-Result "전원 관리 옵션 (앱 실행 후)" "통과" "시작 전과 차이 0줄" }
    else { Add-Result "전원 관리 옵션 (앱 실행 후)" "경고" "시작 전과 차이 $diff 줄 (게임이 실행 중이었다면 자동 부스트일 수 있음)" }
}

# ---------------------------------------------------------------- 8. 보고서
Write-Host "[8/8] 결과 보고서..." -ForegroundColor Cyan
$failCount = @($results | Where-Object { $_.Status -eq "실패" }).Count
$warnCount = @($results | Where-Object { $_.Status -eq "경고" }).Count
$overall = if ($failCount -gt 0) { "실패" } elseif ($warnCount -gt 0) { "경고 있음" } else { "통과" }

$report = @()
$report += "Veloce 검사 보고서"
$report += ("시각: {0:yyyy-MM-dd HH:mm:ss}" -f $startTime)
$report += ("환경: {0} (Build {1}), .NET SDK {2}" -f $os.Caption, $os.BuildNumber, $dotnetVersion)
$report += "커밋: $commit"
$report += "종합: $overall (실패 $failCount, 경고 $warnCount)"
$report += ""
$report += ($results | Format-Table -AutoSize -Wrap | Out-String -Width 200)
$report += "직접 확인할 항목 (자동 점검 안 함):"
$report += "  - 설정 화면에서 한국어/영어 전환, 서비스/시작 프로그램/정리 화면 설명이 바뀌는지"
$report += "  - 창 닫기(X)를 누르면 트레이로 숨는지"
$report += "  - 트레이 아이콘 오른쪽 클릭 -> '종료'로 앱이 끝나는지"
$reportPath = Join-Path $verifyDir "report.txt"
$report | Out-File $reportPath -Encoding utf8

Write-Host ""
$color = if ($failCount -gt 0) { "Red" } elseif ($warnCount -gt 0) { "Yellow" } else { "Green" }
Write-Host "종합 결과: $overall (실패 $failCount, 경고 $warnCount)" -ForegroundColor $color
Write-Host "보고서: $reportPath"
Write-Host ""
Write-Host "직접 확인할 항목:" -ForegroundColor Cyan
Write-Host "  - 설정 화면에서 한국어/영어 전환, 서비스/시작 프로그램/정리 화면 설명이 바뀌는지"
Write-Host "  - 창 닫기(X)를 누르면 트레이로 숨는지"
Write-Host "  - 트레이 아이콘 오른쪽 클릭 -> '종료'로 앱이 끝나는지"
Exit-WithPause $(if ($failCount -gt 0) { 1 } else { 0 })
