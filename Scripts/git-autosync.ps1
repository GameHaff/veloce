# Veloce Git Auto-Sync Script
[CmdletBinding()]
param (
    [string]$RepoPath = ""
)

if ([string]::IsNullOrWhiteSpace($RepoPath)) {
    if ($PSScriptRoot) {
        $RepoPath = (Join-Path $PSScriptRoot "..")
    } else {
        $RepoPath = (Get-Location).Path
    }
}

Set-Location (Resolve-Path $RepoPath).Path
$timestamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
Write-Host "[$timestamp] Starting Git Auto-Sync in $(Get-Location)..." -ForegroundColor Cyan

# 1. Pull latest changes from remote
Write-Host "[$timestamp] 1. Pulling latest changes from remote..." -ForegroundColor Yellow
$pullOutput = & git pull --rebase origin main 2>&1
if ($LASTEXITCODE -ne 0) {
    Write-Host "[$timestamp] Git pull warning / error (ExitCode $LASTEXITCODE):" -ForegroundColor Red
    Write-Host ($pullOutput -join "`n")
} else {
    Write-Host ($pullOutput -join "`n")
}

# 2. Check for local modifications
$status = & git status --porcelain
if ($status) {
    Write-Host "[$timestamp] 2. Detected local changes:" -ForegroundColor Green
    Write-Host ($status -join "`n")
    
    # 3. Add and commit
    Write-Host "[$timestamp] 3. Adding and committing changes..." -ForegroundColor Yellow
    & git add -A
    $commitMsg = "auto: periodic sync $timestamp"
    $commitOutput = & git commit -m $commitMsg 2>&1
    Write-Host ($commitOutput -join "`n")
    
    # 4. Push to remote
    Write-Host "[$timestamp] 4. Pushing changes to origin/main..." -ForegroundColor Green
    $pushOutput = & git push origin main 2>&1
    Write-Host ($pushOutput -join "`n")
    if ($LASTEXITCODE -eq 0) {
        Write-Host "[$timestamp] Auto-Sync completed successfully with new commits." -ForegroundColor Green
    } else {
        Write-Host "[$timestamp] Git push encountered an issue." -ForegroundColor Red
    }
} else {
    Write-Host "[$timestamp] 2. Working tree is clean. No new local changes to commit." -ForegroundColor Gray
}
