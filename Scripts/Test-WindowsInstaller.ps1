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

try {
    $args = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=`"$destination`"")
    Invoke-Installer $setupPath $args
    Invoke-Installer $setupPath $args
    $exe = Join-Path $destination 'Veloce.exe'
    $uninstaller = Join-Path $destination 'unins000.exe'
    if (!(Test-Path $exe) -or !(Test-Path $uninstaller)) { throw 'Installed application or uninstaller missing.' }
    if ((Get-FileHash $exe).Hash -ne (Get-FileHash 'Build/Standalone/Veloce.exe').Hash) { throw 'Installed executable differs from build.' }
    if ((Get-Content $marker) -ne 'preserve-me') { throw 'Update changed user data.' }
    Invoke-Installer $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
    if (Test-Path $exe) { throw 'Uninstall left the installed executable behind.' }
    if ((Get-Content $marker) -ne 'preserve-me') { throw 'Uninstall did not preserve user data.' }
    Invoke-Installer $setupPath $args
    Invoke-Installer $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/PURGEDATA')
    if (Test-Path $data) { throw 'Explicit data removal did not remove Veloce data.' }
    Write-Host 'Installer, in-place update, uninstall and optional data removal passed.'
} finally {
    if (Test-Path $destination) { Remove-Item -LiteralPath $destination -Recurse -Force }
    if (Test-Path $marker) { Remove-Item -LiteralPath $marker -Force }
}
