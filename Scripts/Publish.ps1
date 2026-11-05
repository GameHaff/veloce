# Veloce release build script
# Builds, tests and publishes both distributions into .\Build:
#   Build\Release     - framework-dependent (requires the .NET 8 Desktop Runtime)
#   Build\Standalone  - self-contained single-file Veloce.exe
[CmdletBinding()]
param(
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$app = Join-Path $root "Source\Veloce.App\Veloce.App.csproj"
$buildDir = Join-Path $root "Build"

# dotnet/MSBuild write UTF-8; without this Windows PowerShell decodes it as the OEM code page
# (949 on Korean Windows) and Korean messages turn into "???".
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }

# A test host left over from an earlier run keeps Tests\...\bin\*.dll locked, so the build
# cannot copy them (MSB3026 "being used by another process"). Stop only test hosts started from
# this repository; they hold no system state (opt-in system tests are skipped).
function Get-RepoTestHosts {
    $result = @()
    foreach ($p in @(Get-CimInstance Win32_Process -Filter "Name='testhost.exe' OR Name='testhost.x86.exe' OR Name='dotnet.exe'" -ErrorAction SilentlyContinue)) {
        $exe = "$($p.ExecutablePath)"
        $cmd = "$($p.CommandLine)"
        $isTestHost = $p.Name -ne 'dotnet.exe' -or $cmd -match 'testhost'
        $inRepo = $exe.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) -or
                  $cmd.IndexOf($root, [StringComparison]::OrdinalIgnoreCase) -ge 0
        if ($isTestHost -and $inRepo) { $result += $p }
    }
    return $result
}

function Stop-LeftoverTestHosts {
    $hosts = @(Get-RepoTestHosts)
    if ($hosts.Count -eq 0) {
        Write-Host "No leftover test host found."
        return
    }
    foreach ($h in $hosts) {
        Write-Host ("Stopping leftover test host PID {0} (started {1}): {2}" -f $h.ProcessId, $h.CreationDate, $h.ExecutablePath) -ForegroundColor Yellow
        try { Stop-Process -Id $h.ProcessId -Force -ErrorAction Stop }
        catch { Write-Host ("  Stop-Process failed: {0}" -f $_.Exception.Message) -ForegroundColor Red }
    }
    foreach ($h in $hosts) { Wait-Process -Id $h.ProcessId -Timeout 15 -ErrorAction SilentlyContinue }

    $still = @(Get-RepoTestHosts)
    if ($still.Count -gt 0) {
        $ids = ($still | ForEach-Object { $_.ProcessId }) -join ", "
        throw "Test host PID $ids is still running and locks the test binaries. End it in Task Manager (Details tab) or restart Windows, then run again."
    }
}

Push-Location $root
try {
    Stop-LeftoverTestHosts
    Write-Host "[1/4] Restoring & building (Release)..." -ForegroundColor Cyan
    dotnet build Veloce.sln -c Release
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }

    if (-not $SkipTests) {
        Write-Host "[2/4] Running tests..." -ForegroundColor Cyan
        dotnet test Tests\Veloce.Tests\Veloce.Tests.csproj -c Release --no-build
        if ($LASTEXITCODE -ne 0) { throw "Tests failed. Use -SkipTests to publish anyway." }
    } else {
        Write-Host "[2/4] Tests skipped." -ForegroundColor Yellow
    }

    Write-Host "[3/4] Publishing framework-dependent release..." -ForegroundColor Cyan
    dotnet publish $app -c Release -r win-x64 --self-contained false -o (Join-Path $buildDir "Release")
    if ($LASTEXITCODE -ne 0) { throw "Publish (Release) failed." }

    Write-Host "[4/4] Publishing self-contained single-file build..." -ForegroundColor Cyan
    dotnet publish $app -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
        -o (Join-Path $buildDir "Standalone")
    if ($LASTEXITCODE -ne 0) { throw "Publish (Standalone) failed." }

    Write-Host "`nDone." -ForegroundColor Green
    Write-Host "  $buildDir\Release\Veloce.exe"
    Write-Host "  $buildDir\Standalone\Veloce.exe"
    Write-Host "Install with: .\Installer\Install-Veloce.ps1"
}
finally {
    Pop-Location
}
