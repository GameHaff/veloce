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

Push-Location $root
try {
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
