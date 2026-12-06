param(
    [switch]$Quiet,
    [switch]$RemoveData
)

# Veloce Safe Uninstallation Script
# Removes shortcuts, startup entries, installed binaries, and optionally cleans configuration data

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "         Veloce - Official Product Uninstaller            " -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host ""

# 1. Terminate running Veloce and Veloce.PowerBroker instances
Write-Host "[1/5] Closing running Veloce processes..." -ForegroundColor Yellow
foreach ($procName in @("Veloce", "Veloce.PowerBroker")) {
    $procs = Get-Process -Name $procName -ErrorAction SilentlyContinue
    if ($procs) {
        Stop-Process -Name $procName -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 1
    }
}

# 2. Remove Shortcuts
Write-Host "[2/5] Removing Desktop and Start Menu shortcuts..." -ForegroundColor Yellow
$desktopShortcut = [System.IO.Path]::Combine([Environment]::GetFolderPath([Environment+SpecialFolder]::Desktop), "Veloce.lnk")
$startMenuShortcut = [System.IO.Path]::Combine([Environment]::GetFolderPath([Environment+SpecialFolder]::Programs), "Veloce.lnk")

if (Test-Path $desktopShortcut) { Remove-Item -Path $desktopShortcut -Force -ErrorAction SilentlyContinue }
if (Test-Path $startMenuShortcut) { Remove-Item -Path $startMenuShortcut -Force -ErrorAction SilentlyContinue }

# 3. Remove Startup Run Key
Write-Host "[3/5] Removing Windows Startup configuration..." -ForegroundColor Yellow
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
if (Get-ItemProperty -Path $runKey -Name "Veloce" -ErrorAction SilentlyContinue) {
    Remove-ItemProperty -Path $runKey -Name "Veloce" -ErrorAction SilentlyContinue
}

# 4. Remove Installed Binaries
Write-Host "[4/5] Checking installed application directory..." -ForegroundColor Yellow
$installDir = [System.IO.Path]::Combine($env:LOCALAPPDATA, "Programs", "Veloce")
if (Test-Path $installDir) {
    Remove-Item -Path $installDir -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "Removed installed binaries at: $installDir" -ForegroundColor Green
}

# 5. User Data & Snapshot Preservation Option
Write-Host "[5/5] Data retention options:" -ForegroundColor Yellow
$appDataDir = [System.IO.Path]::Combine($env:LOCALAPPDATA, "Veloce")

if (Test-Path $appDataDir) {
    Write-Host "Veloce data folder found at: $appDataDir" -ForegroundColor Gray
    Write-Host "Historical Snapshots and Audit Logs are stored here." -ForegroundColor Gray
    $shouldRemoveData = $RemoveData.IsPresent
    if (-not $Quiet -and -not $shouldRemoveData) {
        $choice = Read-Host "Do you want to delete all configuration, logs, and snapshot history? (y/N)"
        $shouldRemoveData = ($choice -eq 'y' -or $choice -eq 'Y')
    }
    if ($shouldRemoveData) {
        Remove-Item -Path $appDataDir -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "Configuration and snapshot data removed." -ForegroundColor Green
    } else {
        Write-Host "Configuration and snapshot data preserved safely." -ForegroundColor Green
    }
}

Write-Host ""
Write-Host "==========================================================" -ForegroundColor Green
Write-Host "    Veloce has been successfully uninstalled.             " -ForegroundColor Green
Write-Host "==========================================================" -ForegroundColor Green
