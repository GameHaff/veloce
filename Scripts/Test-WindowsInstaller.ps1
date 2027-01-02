param([string]$Setup = 'Build/Installer/Veloce-Setup-win-x64.exe')
$ErrorActionPreference = 'Stop'
if (!$env:CI) { throw 'Run this destructive data-removal test only on a disposable CI runner.' }
$setupPath = (Resolve-Path $Setup).Path
$destination = Join-Path $env:RUNNER_TEMP ('Veloce Installer ' + [guid]::NewGuid().ToString('N'))
$data = Join-Path $env:LOCALAPPDATA 'Veloce'
$marker = Join-Path $data 'installer-test-marker.txt'
New-Item -ItemType Directory -Force -Path $data | Out-Null
Set-Content -LiteralPath $marker -Value 'preserve-me'

function Invoke-Installer([string]$file, [string[]]$arguments) {
    $process = Start-Process -FilePath $file -ArgumentList $arguments -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "$file exited with $($process.ExitCode)" }
}

$layersKey = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers'
$exe = Join-Path $destination 'Veloce.exe'
$createdLayersKey = $false

try {
    if (!(Test-Path $layersKey)) {
        New-Item -Path $layersKey -Force | Out-Null
        $createdLayersKey = $true
    }
    Set-ItemProperty -Path $layersKey -Name $exe -Value '~ RUNASADMIN' -Type String

    $args = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=`"$destination`"")
    Invoke-Installer $setupPath $args
    $afterFirstInstall = (Get-ItemProperty -Path $layersKey -ErrorAction SilentlyContinue).PSObject.Properties[$exe]
    if ($null -ne $afterFirstInstall) {
        throw "Installer did not clear legacy RUNASADMIN flag (found: '$($afterFirstInstall.Value)')."
    }

    Set-ItemProperty -Path $layersKey -Name $exe -Value '~ RUNASADMIN HIGHDPIAWARE' -Type String
    Invoke-Installer $setupPath $args
    $afterSecondInstall = (Get-ItemProperty -Path $layersKey -ErrorAction SilentlyContinue).PSObject.Properties[$exe]
    if ($null -eq $afterSecondInstall -or $afterSecondInstall.Value -ne '~ HIGHDPIAWARE') {
        $actual = if ($null -eq $afterSecondInstall) { '<missing>' } else { $afterSecondInstall.Value }
        throw "Installer did not preserve non-RUNASADMIN compatibility flags (expected: '~ HIGHDPIAWARE', actual: '$actual')."
    }

    $broker = Join-Path $destination 'Veloce.PowerBroker.exe'
    $presentMon = Join-Path $destination 'Tools\PresentMon-2.6.0-x64.exe'
    $pmLicense = Join-Path $destination 'Licenses\PresentMon-LICENSE.txt'
    $pmThirdParty = Join-Path $destination 'Licenses\PresentMon-THIRD_PARTY.txt'
    $uninstaller = Join-Path $destination 'unins000.exe'
    $expectedPresentMonSha256 = 'B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF'
    if (!(Test-Path $exe) -or !(Test-Path $broker) -or !(Test-Path $uninstaller)) { throw 'Installed application, power broker, or uninstaller missing.' }
    if (!(Test-Path $presentMon) -or !(Test-Path $pmLicense) -or !(Test-Path $pmThirdParty)) { throw 'Default PresentMon bundle or license files missing.' }
    if ((Get-FileHash $presentMon -Algorithm SHA256).Hash -ne $expectedPresentMonSha256) { throw 'Installed PresentMon SHA-256 mismatch.' }
    if ((Get-FileHash $exe).Hash -ne (Get-FileHash 'Build/Standalone/Veloce.exe').Hash) { throw 'Installed executable differs from build.' }
    if ((Get-FileHash $broker).Hash -ne (Get-FileHash 'Build/Standalone/Veloce.PowerBroker.exe').Hash) { throw 'Installed power broker differs from build.' }
    if ((Get-Content $marker) -ne 'preserve-me') { throw 'Update changed user data.' }
    Invoke-Installer $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
    if ((Test-Path $exe) -or (Test-Path $broker) -or (Test-Path $presentMon) -or (Test-Path $pmLicense) -or (Test-Path $pmThirdParty)) { throw 'Uninstall left installed binaries or PresentMon files behind.' }
    if ((Get-Content $marker) -ne 'preserve-me') { throw 'Uninstall did not preserve user data.' }
    $noPmArgs = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/TASKS=!presentmon', "/DIR=`"$destination`"")
    Invoke-Installer $setupPath $noPmArgs
    if (!(Test-Path $exe) -or !(Test-Path $broker)) { throw 'Core binaries missing when installing without PresentMon.' }
    if ((Test-Path $presentMon) -or (Test-Path $pmLicense) -or (Test-Path $pmThirdParty)) { throw 'PresentMon files were installed despite /TASKS=!presentmon.' }
    Invoke-Installer $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
    Invoke-Installer $setupPath $args
    Invoke-Installer $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/PURGEDATA')
    if (Test-Path $data) { throw 'Explicit data removal did not remove Veloce data.' }
    Write-Host 'Installer, in-place update, legacy RUNASADMIN cleanup, default PresentMon bundle, unchecked task, uninstall and optional data removal passed.'
} finally {
    if (Test-Path $layersKey) {
        Remove-ItemProperty -Path $layersKey -Name $exe -ErrorAction SilentlyContinue
        if ($createdLayersKey -and (Get-Item -Path $layersKey).Property.Count -eq 0) {
            Remove-Item -Path $layersKey -ErrorAction SilentlyContinue
        }
    }
    if (Test-Path $destination) { Remove-Item -LiteralPath $destination -Recurse -Force }
    if (Test-Path $marker) { Remove-Item -LiteralPath $marker -Force }
}
