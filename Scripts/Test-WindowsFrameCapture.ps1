param([switch]$Local)

$ErrorActionPreference = 'Stop'

if (-not $Local -and ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows')) {
    throw 'This test requires a disposable GitHub-hosted Windows runner (or pass -Local for host checks).'
}

$results = New-Item -ItemType Directory -Force WindowsIntegrationResults
$statusPath = Join-Path $results.FullName 'frame-capture-status.json'

function Write-CaptureStatus([string]$Status, [string]$Reason, [string[]]$Reasons = @()) {
    $payload = [ordered]@{
        status = $Status
        mode = if ($Local) { 'local' } else { 'ci' }
        reason = $Reason
        checkedAt = (Get-Date).ToUniversalTime().ToString('o')
    }
    if ($Reasons.Count -gt 0) {
        $payload.reasons = $Reasons
    }
    $payload | ConvertTo-Json | Set-Content -LiteralPath $statusPath -Encoding UTF8
}

$localReasons = [System.Collections.Generic.List[string]]::new()
if ($Local) {
    $dataDir = if (-not [string]::IsNullOrWhiteSpace($env:VELOCE_DATA_DIR)) {
        $env:VELOCE_DATA_DIR
    } else {
        Join-Path $env:LOCALAPPDATA 'Veloce'
    }
    $configPath = Join-Path $dataDir 'config.json'
    $autoCaptureEnabled = $false
    if (Test-Path -LiteralPath $configPath) {
        try {
            $cfg = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
            $prop = $cfg.PSObject.Properties['EnableAutoPerformanceCapture']
            if ($null -ne $prop) {
                $autoCaptureEnabled = [bool]$prop.Value
            }
        } catch {
            Write-Warning "Could not parse $configPath to check EnableAutoPerformanceCapture: $($_.Exception.Message)"
        }
    }
    if (-not $autoCaptureEnabled) {
        $localReasons.Add('EnableAutoPerformanceCapture가 false(또는 미설정 기본값)로 설정되어 자동 PresentMon 캡처 검증을 수행하지 않았습니다. (수동 캡처 Ctrl+Shift+F10 또는 설정 활성화 후 재실행 가능)')
    }
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = if (Test-Path -LiteralPath $vswhere) {
    & $vswhere -latest -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
} else {
    $null
}
$environment = if (-not [string]::IsNullOrWhiteSpace($vs)) {
    Join-Path $vs 'Common7/Tools/VsDevCmd.bat'
} else {
    $null
}
if ([string]::IsNullOrWhiteSpace($environment) -or -not (Test-Path -LiteralPath $environment)) {
    if ($Local) {
        $localReasons.Add('Visual Studio C++ 빌드 도구(cl.exe / VsDevCmd.bat)가 설치되어 있지 않아 FramePresenter 기반 PresentMon 캡처 검증을 수행하지 않았습니다.')
    } else {
        throw 'Visual Studio C++ build tools (cl.exe / VsDevCmd.bat) are required on the CI runner.'
    }
}

if ($Local -and $localReasons.Count -gt 0) {
    $reasonArray = $localReasons.ToArray()
    $combinedReason = $reasonArray -join ' / '
    Write-CaptureStatus 'not_executed' $combinedReason $reasonArray
    Write-Host "[미수행] $combinedReason"
    exit 0
}

$tempBase = if (-not [string]::IsNullOrWhiteSpace($env:RUNNER_TEMP)) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$root = New-Item -ItemType Directory -Force (Join-Path $tempBase 'veloce-frames')
$presentMon = Join-Path $root.FullName 'PresentMon-2.6.0-x64.exe'
Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/GameTechDev/PresentMon/releases/download/v2.6.0/PresentMon-2.6.0-x64.exe' -OutFile $presentMon -TimeoutSec 60
if ((Get-FileHash $presentMon -Algorithm SHA256).Hash -ne 'b2a706bc6ad475749e3b7e3409263aa1e6906d45bdcf993f6dbc0f660188f1af') {
    throw 'Unexpected PresentMon release checksum.'
}

$trace = Join-Path $root.FullName 'test_case_2.etl'
Invoke-WebRequest -UseBasicParsing -Uri 'https://raw.githubusercontent.com/GameTechDev/PresentMon/v2.6.0/Tests/Gold/test_case_2.etl' -OutFile $trace -TimeoutSec 60
if ((Get-FileHash $trace -Algorithm SHA256).Hash -ne '71194538cf20cce3ada1febce98dd12e978920db00adee7fdd1af2886983faf3') {
    throw 'Unexpected PresentMon reference trace checksum.'
}

$source = (Resolve-Path 'Tests/Fixtures/FramePresenter.cpp').Path
$renderer = Join-Path $root.FullName 'FramePresenter.exe'
$command = '"{0}" -arch=x64 && cl /nologo /EHsc "{1}" /Fe:"{2}" /Fo:"{3}" /link d3d11.lib dxgi.lib user32.lib /SUBSYSTEM:WINDOWS' -f $environment, $source, $renderer, (Join-Path $root.FullName 'FramePresenter.obj')
cmd.exe /d /c $command
if ($LASTEXITCODE -ne 0) { throw 'Could not build the D3D frame verification fixture.' }

$env:VELOCE_WINDOWS_INTEGRATION = 'performance'
$env:VELOCE_TEST_PRESENTER = $renderer
$env:VELOCE_TEST_ETL = $trace
$env:VELOCE_TEST_PRESENTMON = $presentMon
$env:VELOCE_TEST_FRAME_RESULT = Join-Path $results.FullName 'displayed-frames.json'
$testFilter = 'FullyQualifiedName~CaptureReadsRealEtwFrames|FullyQualifiedName~CaptureReadsRecordedEtwFrames'
if ($Local) {
    $reason = '로컬 실행에서는 GitHub-hosted 전용 조건을 건너뛰고 FramePresenter.exe 및 PresentMon 준비만 검증했습니다. 실제 ETW 캡처 테스트는 CI Windows 러너 또는 앱 수동 캡처(Ctrl+Shift+F10)로 확인하세요.'
    Write-CaptureStatus 'not_executed' $reason
    Write-Host "[미수행] $reason"
    exit 0
}
dotnet test Tests/Veloce.Tests/Veloce.Tests.csproj -c Release --no-build --no-restore --filter $testFilter --logger 'trx;LogFileName=frame-capture.trx' --results-directory $results.FullName
if ($LASTEXITCODE -ne 0) { throw 'The PresentMon integration test failed.' }
Write-CaptureStatus 'passed' 'CI PresentMon ETW capture verification passed.'
