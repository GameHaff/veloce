param(
    [string]$InstallDir = "$env:LOCALAPPDATA\Programs\Veloce",
    [switch]$Quiet,
    [switch]$RemoveData
)

$ErrorActionPreference = 'Stop'
$InstallDir = [IO.Path]::GetFullPath($InstallDir)
$installPrefix = $InstallDir.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar

# Veloce Safe Uninstallation Script
# Removes shortcuts, startup entries, installed binaries, and optionally cleans configuration data

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "         Veloce - Official Product Uninstaller            " -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host ""

# 1. Terminate running Veloce and Veloce.PowerBroker instances belonging to this install directory
Write-Host "[1/5] Closing running Veloce processes in '$InstallDir'..." -ForegroundColor Yellow
foreach ($procName in @("Veloce", "Veloce.PowerBroker")) {
    $procs = Get-Process -Name $procName -ErrorAction SilentlyContinue
    foreach ($proc in $procs) {
        try {
            $procPath = $proc.Path
            if ($procPath -and $procPath.StartsWith($installPrefix, [StringComparison]::OrdinalIgnoreCase)) {
                Stop-Process -Id $proc.Id -Force -ErrorAction Stop
            }
        } catch {
            Write-Warning "Could not stop process $($proc.Name) (PID $($proc.Id)): $($_.Exception.Message)"
        }
    }
}
Start-Sleep -Seconds 1

# 2. Remove Shortcuts
Write-Host "[2/5] Removing Desktop and Start Menu shortcuts..." -ForegroundColor Yellow
$desktopShortcut = [System.IO.Path]::Combine([Environment]::GetFolderPath([Environment+SpecialFolder]::Desktop), "Veloce.lnk")
$startMenuShortcut = [System.IO.Path]::Combine([Environment]::GetFolderPath([Environment+SpecialFolder]::Programs), "Veloce.lnk")

if (Test-Path -LiteralPath $desktopShortcut) { Remove-Item -LiteralPath $desktopShortcut -Force -ErrorAction SilentlyContinue }
if (Test-Path -LiteralPath $startMenuShortcut) { Remove-Item -LiteralPath $startMenuShortcut -Force -ErrorAction SilentlyContinue }

# 3. Remove Startup Run Key
Write-Host "[3/5] Removing Windows Startup configuration..." -ForegroundColor Yellow
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
if (Get-ItemProperty -Path $runKey -Name "Veloce" -ErrorAction SilentlyContinue) {
    Remove-ItemProperty -Path $runKey -Name "Veloce" -ErrorAction SilentlyContinue
}

# 4. Remove Installed Binaries
$hadError = $false
Write-Host "[4/5] Checking installed application directory..." -ForegroundColor Yellow
if (Test-Path -LiteralPath $InstallDir) {
    try {
        Remove-Item -LiteralPath $InstallDir -Recurse -Force -ErrorAction Stop
        Write-Host "Removed installed binaries at: $InstallDir" -ForegroundColor Green
    } catch {
        $hadError = $true
        Write-Error "Failed to remove installed binaries at '$InstallDir': $($_.Exception.Message)" -ErrorAction Continue
    }
}

# 5. User Data & Snapshot Preservation Option
Write-Host "[5/5] Data retention options:" -ForegroundColor Yellow
$appDataDir = [System.IO.Path]::Combine($env:LOCALAPPDATA, "Veloce")

if (Test-Path -LiteralPath $appDataDir) {
    Write-Host "Veloce data folder found at: $appDataDir" -ForegroundColor Gray
    Write-Host "Historical Snapshots and Audit Logs are stored here." -ForegroundColor Gray
    $shouldRemoveData = $RemoveData.IsPresent
    if (-not $Quiet -and -not $shouldRemoveData) {
        $choice = Read-Host "Do you want to delete all configuration, logs, and snapshot history? (y/N)"
        $shouldRemoveData = ($choice -eq 'y' -or $choice -eq 'Y')
    }
    if ($shouldRemoveData) {
        try {
            Remove-Item -LiteralPath $appDataDir -Recurse -Force -ErrorAction Stop
            Write-Host "Configuration and snapshot data removed." -ForegroundColor Green
        } catch {
            $hadError = $true
            Write-Error "Failed to remove user data at '$appDataDir': $($_.Exception.Message)" -ErrorAction Continue
        }
    } else {
        Write-Host "Configuration and snapshot data preserved safely." -ForegroundColor Green
    }
}

Write-Host ""
if ($hadError) {
    Write-Host "Uninstall completed with errors. Review messages above." -ForegroundColor Red
    exit 1
}
Write-Host "==========================================================" -ForegroundColor Green
Write-Host "    Veloce has been successfully uninstalled.             " -ForegroundColor Green
Write-Host "==========================================================" -ForegroundColor Green
