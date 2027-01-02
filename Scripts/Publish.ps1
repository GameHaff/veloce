[CmdletBinding()]
param(
    [ValidateSet("win-x64", "win-arm64", "all")]
    [string]$Runtime = "all",
    [string]$Configuration = "Release",
    [switch]$BuildInstaller,
    [switch]$Sign,
    [string]$Thumbprint = "",
    [string]$PfxPath = "",
    [string]$PfxPassword = "",
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$appProj = Join-Path $repoRoot "Source/Veloce.App/Veloce.App.csproj"
$brokerProj = Join-Path $repoRoot "Source/Veloce.PowerBroker/Veloce.PowerBroker.csproj"
$issPath = Join-Path $repoRoot "Installer/Veloce.iss"

[xml]$appXml = Get-Content -Path $appProj -Encoding UTF8
$appVersion = ($appXml.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($appVersion)) { $appVersion = "2.0.0.0" }
elseif ($appVersion -match '^\d+\.\d+\.\d+$') { $appVersion = "$appVersion.0" }

function Resolve-SignTool {
    $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $kits = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if ($kits) { return $kits.FullName }
    throw "signtool.exe not found. Install Windows SDK Signing Tools."
}

function Invoke-CodeSign {
    param([string]$FilePath)
    if (-not $Sign) { return }
    $signTool = Resolve-SignTool
    $args = @("sign", "/fd", "SHA256", "/tr", $TimestampUrl, "/td", "SHA256")
    if (-not [string]::IsNullOrWhiteSpace($PfxPath)) {
        if (-not (Test-Path $PfxPath)) { throw "PFX file not found: $PfxPath" }
        $args += @("/f", $PfxPath)
        if (-not [string]::IsNullOrWhiteSpace($PfxPassword)) {
            $args += @("/p", $PfxPassword)
        }
    }
    elseif (-not [string]::IsNullOrWhiteSpace($Thumbprint)) {
        $args += @("/sha1", $Thumbprint)
    }
    else {
        throw "When -Sign is specified, either -PfxPath or -Thumbprint must be provided."
    }
    $args += $FilePath

    & $signTool @args
    if ($LASTEXITCODE -ne 0) {
        throw "signtool failed for $FilePath with exit code $LASTEXITCODE"
    }
    $sig = Get-AuthenticodeSignature -FilePath $FilePath
    if ($sig.Status -in @("HashMismatch", "NotSigned", "Revoked", "Incompatible", "NotSupportedFileFormat")) {
        throw "Authenticode verification failed for $FilePath ($($sig.Status))"
    }
}

function Write-AndVerifySha256 {
    param([string]$FilePath)
    $fileName = Split-Path -Leaf $FilePath
    $hash = (Get-FileHash -Path $FilePath -Algorithm SHA256).Hash.ToLowerInvariant()
    $shaPath = "$FilePath.sha256"
    "$hash  $fileName" | Set-Content -Encoding ascii -Path $shaPath

    $recorded = ((Get-Content -Path $shaPath -Raw).Trim() -split '\s+')[0].ToLowerInvariant()
    $recomputed = (Get-FileHash -Path $FilePath -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($recorded -ne $recomputed) {
        throw "SHA256 mismatch for $FilePath"
    }
}

$rids = if ($Runtime -eq "all") { @("win-x64", "win-arm64") } else { @($Runtime) }

foreach ($rid in $rids) {
    $outDir = Join-Path $repoRoot "Build/Release-$rid"
    $brokerTempDir = Join-Path $repoRoot "Build/BrokerTemp-$rid"
    if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }
    if (Test-Path $brokerTempDir) { Remove-Item -Recurse -Force $brokerTempDir }
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    New-Item -ItemType Directory -Force -Path $brokerTempDir | Out-Null

    Write-Host "Publishing Veloce.App ($Configuration, $rid)..."
    dotnet publish $appProj `
        --configuration $Configuration `
        --runtime $rid `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None -p:DebugSymbols=false `
        --output $outDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for Veloce.App ($rid)" }

    Write-Host "Publishing Veloce.PowerBroker ($Configuration, $rid)..."
    dotnet publish $brokerProj `
        --configuration $Configuration `
        --runtime $rid `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None -p:DebugSymbols=false `
        --output $brokerTempDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for Veloce.PowerBroker ($rid)" }

    $appExe = Join-Path $outDir "Veloce.exe"
    $brokerExe = Join-Path $outDir "Veloce.PowerBroker.exe"
    Copy-Item -LiteralPath (Join-Path $brokerTempDir "Veloce.PowerBroker.exe") -Destination $brokerExe -Force
    Remove-Item -Recurse -Force $brokerTempDir -ErrorAction SilentlyContinue
    if (-not (Test-Path $appExe) -or (Get-Item $appExe).Length -le 0) { throw "Missing or empty $appExe" }
    if (-not (Test-Path $brokerExe) -or (Get-Item $brokerExe).Length -le 0) { throw "Missing or empty $brokerExe" }

    Invoke-CodeSign -FilePath $appExe
    Invoke-CodeSign -FilePath $brokerExe

    Write-AndVerifySha256 -FilePath $appExe
    Write-AndVerifySha256 -FilePath $brokerExe

    $zipPath = Join-Path $outDir "Veloce-portable-$rid.zip"
    Compress-Archive -Path $appExe, $brokerExe, "$appExe.sha256", "$brokerExe.sha256" -DestinationPath $zipPath -Force
    Write-AndVerifySha256 -FilePath $zipPath

    if ($BuildInstaller -and $rid -eq "win-x64") {
        $isccCmd = Get-Command iscc.exe -ErrorAction SilentlyContinue
        $iscc = if ($isccCmd) { $isccCmd.Source } else { $null }
        if (-not $iscc) {
            $fallbackIscc = Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"
            if (Test-Path -LiteralPath $fallbackIscc) { $iscc = $fallbackIscc }
        }
        if (-not $iscc) { throw "iscc.exe not found for -BuildInstaller" }
        $installerOutDir = Join-Path $repoRoot "Build/Installer-$rid"
        New-Item -ItemType Directory -Force -Path $installerOutDir | Out-Null
        $presentMonFile = & (Join-Path $repoRoot "Scripts/Ensure-PresentMon.ps1")
        if ([string]::IsNullOrWhiteSpace($presentMonFile) -or -not (Test-Path -LiteralPath $presentMonFile)) {
            throw "Failed to prepare verified PresentMon 2.6.0 x64 binary for installer."
        }

        $isccArgs = @(
            "/DSourceDir=$outDir",
            "/DOutputDir=$installerOutDir",
            "/DAppVersion=$appVersion",
            "/DPresentMonFile=$presentMonFile"
        )
        $isccArgs += $issPath
        & $iscc @isccArgs
        if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

        $setupExe = Join-Path $installerOutDir "Veloce-Setup-win-x64.exe"
        Invoke-CodeSign -FilePath $setupExe
        Write-AndVerifySha256 -FilePath $setupExe
    }

    Write-Host "Completed package build for $rid in $outDir"
}
