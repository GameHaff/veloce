$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'This test requires a disposable GitHub-hosted Windows runner.'
}

$results = New-Item -ItemType Directory -Force WindowsIntegrationResults
$root = New-Item -ItemType Directory -Force (Join-Path $env:RUNNER_TEMP 'veloce-frames')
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

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
$environment = Join-Path $vs 'Common7/Tools/VsDevCmd.bat'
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
dotnet test Tests/Veloce.Tests/Veloce.Tests.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName~CaptureReadsRealEtwFrames|FullyQualifiedName~CaptureReadsRecordedEtwFrames' --logger 'trx;LogFileName=frame-capture.trx' --results-directory $results.FullName
if ($LASTEXITCODE -ne 0) { throw 'The PresentMon integration test failed.' }
