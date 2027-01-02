# Veloce PowerShell Installer Script
param(
    [string]$InstallDir = "$env:LOCALAPPDATA\Programs\Veloce",
    [switch]$CreateDesktopShortcut = $true,
    [switch]$CreateStartMenuShortcut = $true,
    [switch]$LaunchAfterInstall = $true
)

$ErrorActionPreference = 'Stop'

Write-Host "========================================" -ForegroundColor Cyan
Write-Host "     ⚡ Veloce Setup & Installer        " -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan

$InstallDir = [IO.Path]::GetFullPath($InstallDir)
$projectRoot = Split-Path -Parent $PSScriptRoot
$sourceExe = Join-Path $projectRoot "Build\Standalone\Veloce.exe"
$sourceBroker = Join-Path $projectRoot "Build\Standalone\Veloce.PowerBroker.exe"
if (-not (Test-Path -LiteralPath $sourceExe)) {
    Write-Host "[ERROR] Build\Standalone\Veloce.exe not found. Build the portable executable first." -ForegroundColor Red
    exit 1
}
if (-not (Test-Path -LiteralPath $sourceBroker)) {
    Write-Host "[ERROR] Build\Standalone\Veloce.PowerBroker.exe not found. Build the portable executable first." -ForegroundColor Red
    exit 1
}

$sourceHash = (Get-FileHash -LiteralPath $sourceExe -Algorithm SHA256).Hash
$brokerSourceHash = (Get-FileHash -LiteralPath $sourceBroker -Algorithm SHA256).Hash
Write-Host "[1/4] Preparing installation directory at '$InstallDir'..." -ForegroundColor Gray
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null

Write-Host "[2/4] Deploying Veloce binaries (SHA256: $sourceHash)..." -ForegroundColor Gray
$targetExe = Join-Path $InstallDir "Veloce.exe"
$stagedExe = Join-Path $InstallDir ('.veloce-' + [guid]::NewGuid().ToString('N') + '.tmp')
try {
    Copy-Item -LiteralPath $sourceExe -Destination $stagedExe
    $targetHash = (Get-FileHash -LiteralPath $stagedExe -Algorithm SHA256).Hash
    if ($sourceHash -ne $targetHash) { throw 'Installation verification failed: Binary hash mismatch.' }
    if (Test-Path -LiteralPath $targetExe) {
        [IO.File]::Replace($stagedExe, $targetExe, [NullString]::Value)
    } else {
        [IO.File]::Move($stagedExe, $targetExe)
    }
} finally {
    if (Test-Path -LiteralPath $stagedExe) { Remove-Item -LiteralPath $stagedExe -Force }
}

$targetBroker = Join-Path $InstallDir "Veloce.PowerBroker.exe"
$stagedBroker = Join-Path $InstallDir ('.veloce-broker-' + [guid]::NewGuid().ToString('N') + '.tmp')
try {
    Copy-Item -LiteralPath $sourceBroker -Destination $stagedBroker
    $brokerTargetHash = (Get-FileHash -LiteralPath $stagedBroker -Algorithm SHA256).Hash
    if ($brokerSourceHash -ne $brokerTargetHash) { throw 'Installation verification failed: Broker hash mismatch.' }
    if (Test-Path -LiteralPath $targetBroker) {
        [IO.File]::Replace($stagedBroker, $targetBroker, [NullString]::Value)
    } else {
        [IO.File]::Move($stagedBroker, $targetBroker)
    }
} finally {
    if (Test-Path -LiteralPath $stagedBroker) { Remove-Item -LiteralPath $stagedBroker -Force }
}
Write-Host "Deployed Veloce.PowerBroker.exe (SHA256: $brokerTargetHash)" -ForegroundColor Gray

# Create Shortcuts via WScript.Shell
$wsh = if ($CreateDesktopShortcut -or $CreateStartMenuShortcut) { New-Object -ComObject WScript.Shell }

if ($CreateDesktopShortcut) {
    Write-Host "[3/4] Creating Desktop Shortcut..." -ForegroundColor Gray
    $desktopPath = [Environment]::GetFolderPath("Desktop")
    $shortcut = $wsh.CreateShortcut((Join-Path $desktopPath "Veloce.lnk"))
    $shortcut.TargetPath = $targetExe
    $shortcut.WorkingDirectory = $InstallDir
    $shortcut.Description = "Veloce - Gaming & System Optimization Platform"
    $shortcut.Save()
}

if ($CreateStartMenuShortcut) {
    Write-Host "[4/4] Creating Start Menu Shortcut..." -ForegroundColor Gray
    $programsPath = [Environment]::GetFolderPath("Programs")
    $shortcut = $wsh.CreateShortcut((Join-Path $programsPath "Veloce.lnk"))
    $shortcut.TargetPath = $targetExe
    $shortcut.WorkingDirectory = $InstallDir
    $shortcut.Description = "Veloce - Gaming & System Optimization Platform"
    $shortcut.Save()
}

Write-Host "`n[SUCCESS] Veloce installed successfully!" -ForegroundColor Green
Write-Host "Location: $targetExe" -ForegroundColor White
Write-Host "SHA256:   $targetHash" -ForegroundColor Gray

if ($LaunchAfterInstall) {
    Write-Host "Launching Veloce..." -ForegroundColor Cyan
    Start-Process $targetExe
}
