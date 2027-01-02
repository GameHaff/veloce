$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'This test requires a disposable GitHub-hosted Windows runner.'
}

$results = New-Item -ItemType Directory -Force WindowsIntegrationResults
$root = New-Item -ItemType Directory (Join-Path $env:RUNNER_TEMP ('veloce-host-' + [guid]::NewGuid().ToString('N')))
$env:VELOCE_TEST_SERVICE = 'VeloceIntegrationTest' + [guid]::NewGuid().ToString('N')
$env:VELOCE_CLEANER_SANDBOX = Join-Path $root.FullName 'cleaner'
$temp = Join-Path $env:VELOCE_CLEANER_SANDBOX 'temp'
New-Item -ItemType Directory -Force $temp | Out-Null
$serviceCreated = $false
$dependentCreated = $false
$env:VELOCE_TEST_DEPENDENT_SERVICE = $env:VELOCE_TEST_SERVICE + 'Dependent'
$taskCreated = $false
$taskName = 'VeloceIntegrationTest' + [guid]::NewGuid().ToString('N')
$env:VELOCE_TEST_TASK_PATH = "\$taskName"
try {
    $source = Join-Path $root.FullName 'DisposableService.cs'
    $exe = Join-Path $root.FullName 'DisposableService.exe'
    @"
using System.ServiceProcess;

public sealed class DisposableService : ServiceBase
{
    public DisposableService(string name) { ServiceName = name; CanStop = true; }
    public static void Main(string[] args) { Run(new DisposableService(args[0])); }
}
"@ | Set-Content $source -Encoding ASCII
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    & $compiler /nologo /target:exe /reference:System.ServiceProcess.dll "/out:$exe" $source
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the disposable service.' }
    $binaryPath = '"' + $exe + '"'
    New-Service -Name $env:VELOCE_TEST_SERVICE -BinaryPathName "$binaryPath $env:VELOCE_TEST_SERVICE" -StartupType Manual | Out-Null
    $serviceCreated = $true
    New-Service -Name $env:VELOCE_TEST_DEPENDENT_SERVICE -BinaryPathName "$binaryPath $env:VELOCE_TEST_DEPENDENT_SERVICE" `
        -DependsOn $env:VELOCE_TEST_SERVICE -StartupType Manual | Out-Null
    $dependentCreated = $true
    $action = New-ScheduledTaskAction -Execute "$env:WINDIR/System32/cmd.exe" -Argument '/c exit 0'
    Register-ScheduledTask -TaskName $taskName -Action $action -Force | Out-Null
    $taskCreated = $true

    $env:VELOCE_WINDOWS_INTEGRATION = 'mutations'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
    $testDll = (Resolve-Path 'Tests/Veloce.Tests/bin/Release/net10.0-windows/Veloce.Tests.dll').Path
    $filter = '--TestCaseFilter:FullyQualifiedName~CleanerDeletesSelected|FullyQualifiedName~ServiceManagerStartsAndStops|FullyQualifiedName~ScheduledTasksReturnsRegistered|FullyQualifiedName~ProcessPriority_ElevateAndRestore'
    dotnet vstest $testDll $filter '--Logger:trx;LogFileName=windows-host-mutations.trx' "--ResultsDirectory:$($results.FullName)"
    if ($LASTEXITCODE -ne 0) { throw 'The Windows file or service test failed.' }
    [xml]$trx = Get-Content (Join-Path $results.FullName 'windows-host-mutations.trx') -Raw
    if ($trx.TestRun.ResultSummary.Counters.passed -ne '4') { throw 'All four system management checks must execute and pass.' }
}
finally {
    if ($taskCreated) { Unregister-ScheduledTask -TaskName $taskName -Confirm:$false }
    if ($dependentCreated) {
        Stop-Service -Name $env:VELOCE_TEST_DEPENDENT_SERVICE -ErrorAction SilentlyContinue
        sc.exe delete $env:VELOCE_TEST_DEPENDENT_SERVICE
        if ($LASTEXITCODE -ne 0) { throw 'Could not remove the dependent test service.' }
    }
    if ($serviceCreated) {
        Stop-Service -Name $env:VELOCE_TEST_SERVICE -ErrorAction SilentlyContinue
        sc.exe delete $env:VELOCE_TEST_SERVICE
        if ($LASTEXITCODE -ne 0) { throw 'Could not remove the test service.' }
    }
    Remove-Item $root.FullName -Recurse -Force
}
