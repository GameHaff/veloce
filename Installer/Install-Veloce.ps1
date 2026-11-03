# Veloce PowerShell Installer Script
param(
    [string]$InstallDir = "$env:LOCALAPPDATA\Programs\Veloce",
    [switch]$CreateDesktopShortcut = $true,
    [switch]$CreateStartMenuShortcut = $true,
    [switch]$LaunchAfterInstall = $true
)

Write-Host "========================================" -ForegroundColor Cyan
Write-Host "     ⚡ Veloce Setup & Installer        " -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan

$projectRoot = Split-Path -Parent $PSScriptRoot
$sourceExe = Join-Path $projectRoot "Build\Standalone\Veloce.exe"
if (-not (Test-Path $sourceExe)) {
    $sourceExe = Join-Path $projectRoot "Build\Release\Veloce.exe"
}

if (-not (Test-Path $sourceExe)) {
    Write-Host "[ERROR] Veloce.exe not found in Build output. Please run Scripts\Publish.ps1 first." -ForegroundColor Red
    exit 1
}

$sourceHash = (Get-FileHash -Path $sourceExe -Algorithm SHA256).Hash
Write-Host "[1/4] Preparing installation directory at '$InstallDir'..." -ForegroundColor Gray
# Stop a running instance so its files can be replaced (it restores active boosts on next start).
Get-Process -Name "Veloce" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500
if (Test-Path $InstallDir) {
    Get-ChildItem -Path $InstallDir -Recurse | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
}
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null

Write-Host "[2/4] Deploying Veloce binaries (SHA256: $sourceHash)..." -ForegroundColor Gray
Copy-Item (Split-Path $sourceExe -Parent)\* -Destination $InstallDir -Recurse -Force

$targetExe = Join-Path $InstallDir "Veloce.exe"
$targetHash = (Get-FileHash -Path $targetExe -Algorithm SHA256).Hash
if ($sourceHash -ne $targetHash) {
    Write-Host "[ERROR] Installation verification failed: Binary hash mismatch." -ForegroundColor Red
    exit 1
}

# Create Shortcuts via WScript.Shell
$wsh = New-Object -ComObject WScript.Shell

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
