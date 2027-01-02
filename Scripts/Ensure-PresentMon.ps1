[CmdletBinding()]
param(
    [string]$Destination = 'Build/ThirdParty/PresentMon-2.6.0-x64.exe'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$url = 'https://github.com/GameTechDev/PresentMon/releases/download/v2.6.0/PresentMon-2.6.0-x64.exe'
$expectedSha256 = 'B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF'

$fullPath = [System.IO.Path]::GetFullPath($Destination)
$parentDir = [System.IO.Path]::GetDirectoryName($fullPath)
if (-not [string]::IsNullOrWhiteSpace($parentDir)) {
    New-Item -ItemType Directory -Force -Path $parentDir | Out-Null
}

function Test-PresentMonHash {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $false }
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    return [string]::Equals($hash, $expectedSha256, [System.StringComparison]::OrdinalIgnoreCase)
}

if (Test-PresentMonHash -Path $fullPath) {
    Write-Output $fullPath
    return
}

if (Test-Path -LiteralPath $fullPath) {
    Remove-Item -LiteralPath $fullPath -Force
}

$tempPath = "$fullPath.$([guid]::NewGuid().ToString('N')).tmp"
$maxAttempts = 3
$downloaded = $false

try {
    for ($attempt = 1; $attempt -le $maxAttempts; $attempt++) {
        try {
            if (Test-Path -LiteralPath $tempPath) {
                Remove-Item -LiteralPath $tempPath -Force
            }
            Invoke-WebRequest -Uri $url -OutFile $tempPath -UseBasicParsing -TimeoutSec 90
            $downloaded = $true
            break
        } catch {
            if ($attempt -eq $maxAttempts) {
                throw "Failed to download PresentMon 2.6.0 x64 after $maxAttempts attempts: $($_.Exception.Message)"
            }
            Start-Sleep -Seconds (2 * $attempt)
        }
    }

    if (-not $downloaded -or -not (Test-PresentMonHash -Path $tempPath)) {
        $actualHash = if (Test-Path -LiteralPath $tempPath) { (Get-FileHash -LiteralPath $tempPath -Algorithm SHA256).Hash } else { '<missing>' }
        throw "PresentMon 2.6.0 x64 SHA-256 mismatch. Expected: $expectedSha256, Actual: $actualHash"
    }

    Move-Item -LiteralPath $tempPath -Destination $fullPath -Force
    Write-Output $fullPath
} finally {
    if (Test-Path -LiteralPath $tempPath) {
        Remove-Item -LiteralPath $tempPath -Force -ErrorAction SilentlyContinue
    }
}
