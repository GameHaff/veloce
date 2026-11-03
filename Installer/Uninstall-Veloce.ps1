# Veloce Safe Uninstallation Script
# Removes shortcuts, startup entries, and optionally cleans configuration data

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "         Veloce - Official Product Uninstaller            " -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host ""

# 1. Terminate running Veloce instances
# Tip: use "Restore System" in Veloce first if a boost is active.
$proc = Get-Process -Name "Veloce" -ErrorAction SilentlyContinue
if ($proc) {
    Write-Host "[1/4] Closing running Veloce process..." -ForegroundColor Yellow
    Stop-Process -Name "Veloce" -Force
    Start-Sleep -Seconds 1
}

# 2. Remove Shortcuts
Write-Host "[2/4] Removing Desktop and Start Menu shortcuts..." -ForegroundColor Yellow
$desktopShortcut = [System.IO.Path]::Combine([Environment]::GetFolderPath([Environment+SpecialFolder]::Desktop), "Veloce.lnk")
$startMenuShortcut = [System.IO.Path]::Combine([Environment]::GetFolderPath([Environment+SpecialFolder]::Programs), "Veloce.lnk")

if (Test-Path $desktopShortcut) { Remove-Item -Path $desktopShortcut -Force }
if (Test-Path $startMenuShortcut) { Remove-Item -Path $startMenuShortcut -Force }

# 3. Remove auto start (Task Scheduler logon task and legacy Run key)
Write-Host "[3/4] Removing Windows Startup configuration..." -ForegroundColor Yellow
schtasks.exe /Query /TN "Veloce AutoStart" *> $null
if ($LASTEXITCODE -eq 0) {
    schtasks.exe /Delete /F /TN "Veloce AutoStart" | Out-Null
}
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
if (Get-ItemProperty -Path $runKey -Name "Veloce" -ErrorAction SilentlyContinue) {
    Remove-ItemProperty -Path $runKey -Name "Veloce" -ErrorAction SilentlyContinue
}

# Remove installed binaries
$installDir = Join-Path $env:LOCALAPPDATA "Programs\Veloce"
if (Test-Path $installDir) {
    Remove-Item -Path $installDir -Recurse -Force -ErrorAction SilentlyContinue
}

# 4. User Data & Snapshot Preservation Option
Write-Host "[4/4] Data retention options:" -ForegroundColor Yellow
$appDataDir = [System.IO.Path]::Combine($env:LOCALAPPDATA, "Veloce")

if (Test-Path $appDataDir) {
    Write-Host "Veloce data folder found at: $appDataDir" -ForegroundColor Gray
    Write-Host "Historical Snapshots and Audit Logs are stored here." -ForegroundColor Gray
    $choice = Read-Host "Do you want to delete all configuration, logs, and snapshot history? (y/N)"
    if ($choice -eq 'y' -or $choice -eq 'Y') {
        Remove-Item -Path $appDataDir -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "✓ Configuration and snapshot data removed." -ForegroundColor Green
    } else {
        Write-Host "✓ Configuration and snapshot data preserved safely." -ForegroundColor Green
    }
}

Write-Host ""
Write-Host "==========================================================" -ForegroundColor Green
Write-Host "    Veloce has been successfully uninstalled.             " -ForegroundColor Green
Write-Host "==========================================================" -ForegroundColor Green
