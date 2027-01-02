$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'This test requires a disposable GitHub-hosted Windows runner.'
}
. "$PSScriptRoot/Get-WindowsTestGame.ps1"

$results = New-Item -ItemType Directory -Force WindowsIntegrationResults
$root = New-Item -ItemType Directory -Force (Join-Path $env:RUNNER_TEMP 'veloce-discovery')

function Download-Installer($uri, $path, $publisher) {
    Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $path -TimeoutSec 120
    $signature = Get-AuthenticodeSignature $path
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch $publisher) {
        throw "Invalid installer signature: $uri ($($signature.Status), $($signature.SignerCertificate.Subject))"
    }
}

function Wait-Installer($process, $seconds) {
    if (-not $process.WaitForExit($seconds * 1000)) {
        Stop-Process -Id $process.Id -Force
        throw 'Installer timed out.'
    }
    if ($process.ExitCode -notin @(0, 3010)) { throw "Installer exit code $($process.ExitCode)" }
}

$report = [ordered]@{ status = 'failed'; steam = [ordered]@{}; epic = [ordered]@{} }
try {
    $steamInstaller = Join-Path $root.FullName 'SteamSetup.exe'
    $epicInstaller = Join-Path $root.FullName 'EpicGamesLauncher.msi'
    Download-Installer 'https://cdn.fastly.steamstatic.com/client/installer/SteamSetup.exe' $steamInstaller 'Valve'
    Download-Installer 'https://launcher-public-service-prod06.ol.epicgames.com/launcher/api/installer/download/EpicGamesLauncherInstaller.msi' $epicInstaller 'Epic Games'
    Wait-Installer (Start-Process $steamInstaller -ArgumentList '/S' -PassThru) 90
    $steamRegistry = 'HKCU:\Software\Valve\Steam'
    $steamPath = (Get-ItemProperty $steamRegistry -Name SteamPath -ErrorAction SilentlyContinue).SteamPath
    if (!$steamPath) {
        $steamPath = (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam' -Name InstallPath -ErrorAction SilentlyContinue).InstallPath
    }
    if (!$steamPath) { $steamPath = Join-Path ${env:ProgramFiles(x86)} 'Steam' }
    if (!(Test-Path (Join-Path $steamPath 'Steam.exe'))) { throw 'The Steam installer did not install the client.' }
    $report.steam.client = $steamPath

    $msiLog = Join-Path $results.FullName 'epic-installer.log'
    Wait-Installer (Start-Process msiexec.exe -ArgumentList "/i `"$epicInstaller`" /qn /norestart /L*v `"$msiLog`"" -PassThru) 180
    $epicClient = @(${env:ProgramFiles(x86)}, $env:ProgramFiles) | ForEach-Object {
        Get-ChildItem (Join-Path $_ 'Epic Games') -Filter EpicGamesLauncher.exe -Recurse -ErrorAction SilentlyContinue
    } | Select-Object -First 1
    if (!$epicClient) { throw 'The Epic installer did not install the client.' }
    $report.epic.client = $epicClient.FullName

    # First try the launcher-native Steam installation without using an account.
    $steamCmd = New-Item -ItemType Directory -Force (Join-Path $root.FullName 'steamcmd')
    $steamZip = Join-Path $root.FullName 'steamcmd.zip'
    $library = New-Item -ItemType Directory -Force (Join-Path $root.FullName 'library')
    $steamApps = New-Item -ItemType Directory -Force (Join-Path $library.FullName 'steamapps')
    $report.steam.gameSource = 'portable game with Steam-format manifest'
    try {
        Invoke-WebRequest -UseBasicParsing -Uri 'https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip' -OutFile $steamZip -TimeoutSec 45
        Expand-Archive $steamZip $steamCmd.FullName
        $steamCmdExe = Join-Path $steamCmd.FullName 'steamcmd.exe'
        if ((Get-AuthenticodeSignature $steamCmdExe).Status -ne 'Valid') { throw 'Could not verify SteamCMD signature.' }
        # The bootstrap executable can relaunch itself while installing updates.
        $bootstrap = Start-Process $steamCmdExe -WorkingDirectory $steamCmd.FullName -ArgumentList '+quit' -RedirectStandardOutput (Join-Path $results.FullName 'steamcmd-bootstrap.log') -RedirectStandardError (Join-Path $results.FullName 'steamcmd-bootstrap-errors.log') -PassThru
        $bootstrapDeadline = (Get-Date).AddSeconds(60)
        do {
            Start-Sleep -Seconds 2
            $updating = @(Get-Process -Name steamcmd -ErrorAction SilentlyContinue |
                Where-Object { $_.Path -eq $steamCmdExe })
        } while ((!$bootstrap.HasExited -or $updating.Count -gt 0) -and (Get-Date) -lt $bootstrapDeadline)
        if (!$bootstrap.HasExited -or $updating.Count -gt 0) {
            $updating | Stop-Process -Force -ErrorAction SilentlyContinue
            if (!$bootstrap.HasExited) { Stop-Process -Id $bootstrap.Id -Force -ErrorAction SilentlyContinue }
            $report.steam.bootstrap = 'stopped after 60 seconds'
        }
        $installArguments = '+@ShutdownOnFailedCommand 1 +@NoPromptForPassword 1 +force_install_dir "{0}" +login anonymous +app_update 1536610 validate +quit' -f $library.FullName
        $client = Start-Process $steamCmdExe -WorkingDirectory $steamCmd.FullName -ArgumentList $installArguments -RedirectStandardOutput (Join-Path $results.FullName 'steamcmd.log') -RedirectStandardError (Join-Path $results.FullName 'steamcmd-errors.log') -PassThru
        if (!$client.WaitForExit(120000)) {
            Stop-Process -Id $client.Id -Force
            throw 'Anonymous SteamCMD game install timed out.'
        }
        if ($client.ExitCode -ne 0) { throw "Anonymous SteamCMD install exited with code $($client.ExitCode)." }
    } catch { $report.steam.nativeInstallError = $_.Exception.Message }

    $game = Get-WindowsTestGame (Join-Path $root.FullName 'download')
    $steamNativeManifest = Join-Path $steamApps.FullName 'appmanifest_1536610.acf'
    $steamNativeExe = Join-Path $library.FullName 'openttd.exe'
    $steamTitle = 'Veloce Steam test - OpenTTD'
    if ((Test-Path $steamNativeManifest) -and (Test-Path $steamNativeExe)) {
        $installDirMatch = [regex]::Match((Get-Content $steamNativeManifest -Raw), '"installdir"\s+"([^"]+)"')
        if (!$installDirMatch.Success) { throw 'SteamCMD created a manifest without an installation directory.' }
        $steamTitle = 'OpenTTD'
        $steamFolder = Join-Path $steamApps.FullName "common/$($installDirMatch.Groups[1].Value)"
        $report.steam.gameSource = 'game and manifest from SteamCMD'
        $steamPayload = Get-ChildItem -Path $library.FullName | Where-Object { $_.Name -ne 'steamapps' }
        New-Item -ItemType Directory -Force $steamFolder | Out-Null
        $steamPayload | Copy-Item -Destination $steamFolder -Recurse
    }
    else {
        $steamFolder = Join-Path $steamApps.FullName 'common/VeloceSteamOpenTTD'
        New-Item -ItemType Directory -Force $steamFolder | Out-Null
        Copy-Item $game.FullName $steamFolder
        @'
"AppState"
{
    "appid" "1536610"
    "name" "Veloce Steam test - OpenTTD"
    "installdir" "VeloceSteamOpenTTD"
}
'@ | Set-Content $steamNativeManifest -Encoding ASCII
    }
    $steamClientApps = New-Item -ItemType Directory -Force (Join-Path $steamPath 'steamapps')
    $vdfPath = $library.FullName.Replace('\', '\\')
    @"
"libraryfolders"
{
    "1"
    {
        "path" "$vdfPath"
    }
}
"@ | Set-Content (Join-Path $steamClientApps.FullName 'libraryfolders.vdf') -Encoding ASCII
    '"AppState" { "name" "Veloce missing game fixture" "installdir" "missing" }' |
        Set-Content (Join-Path $steamApps.FullName 'appmanifest_999999999.acf') -Encoding ASCII

    # Epic Store games require a signed-in account. Stage a real executable and an Epic-format
    # record on the installed launcher's normal manifest path so no account is needed in CI.
    $epicFolder = New-Item -ItemType Directory -Force (Join-Path $root.FullName 'epic-game')
    Copy-Item $game.FullName $epicFolder.FullName
    $epicManifests = New-Item -ItemType Directory -Force (Join-Path $env:ProgramData 'Epic/EpicGamesLauncher/Data/Manifests')
    $epicTitle = 'Veloce Epic test - OpenTTD'
    @{ DisplayName = $epicTitle; InstallLocation = $epicFolder.FullName; LaunchExecutable = 'openttd.exe' } |
        ConvertTo-Json | Set-Content (Join-Path $epicManifests.FullName 'veloce-integration.item') -Encoding ASCII
    @{ DisplayName = 'Veloce missing game fixture'; InstallLocation = $epicFolder.FullName; LaunchExecutable = 'missing.exe' } |
        ConvertTo-Json | Set-Content (Join-Path $epicManifests.FullName 'veloce-missing.item') -Encoding ASCII
    $report.epic.gameSource = 'portable game with Epic-format manifest'
    $expected = @(
        @{ Launcher = 'Steam'; Name = $steamTitle; Path = (Join-Path $steamFolder 'openttd.exe') }
        @{ Launcher = 'Epic'; Name = $epicTitle; Path = (Join-Path $epicFolder.FullName 'openttd.exe') }
    )
    $env:VELOCE_DISCOVERY_FIXTURES = Join-Path $results.FullName 'discovery-expected.json'
    ConvertTo-Json -InputObject $expected -Depth 4 | Set-Content $env:VELOCE_DISCOVERY_FIXTURES -Encoding ASCII
    $env:VELOCE_WINDOWS_INTEGRATION = 'discovery'
    dotnet test Tests/Veloce.Tests/Veloce.Tests.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName~InstalledLaunchersDiscoverGames' --logger 'trx;LogFileName=launcher-discovery.trx' --results-directory $results.FullName
    if ($LASTEXITCODE -ne 0) { throw 'Launcher integration test failed.' }
    [xml]$trx = Get-Content (Join-Path $results.FullName 'launcher-discovery.trx') -Raw
    if ($trx.TestRun.ResultSummary.Counters.passed -ne '1') { throw 'The launcher scan must execute and pass.' }
    $report.status = 'passed'
}
catch {
    $report.error = $_.Exception.Message
    throw
}
finally {
    $report | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $results.FullName 'discovery-report.json') -Encoding UTF8
}
