# Veloce Real-Time Git Watcher & Auto-Sync
[CmdletBinding()]
param (
    [string]$RepoPath = "",
    [int]$IntervalSeconds = 2
)

if ([string]::IsNullOrWhiteSpace($RepoPath)) {
    if ($PSScriptRoot) {
        $RepoPath = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
    } else {
        $RepoPath = (Get-Location).Path
    }
}


# Single-Instance Mutex
$mutexName = "Global\VeloceGitWatchSync_Mutex"
$mutex = $null
$isNewInstance = $false
try {
    $mutex = New-Object System.Threading.Mutex($true, $mutexName, [ref]$isNewInstance)
    if (-not $isNewInstance) {
        exit 0
    }
} catch {}

Set-Location $RepoPath
$logFile = Join-Path $RepoPath "Scripts\git-watch-sync.log"

function Write-SyncLog([string]$msg) {
    $time = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
    $line = "[$time] $msg"
    try {
        Add-Content -Path $logFile -Value $line -Encoding utf8 -ErrorAction SilentlyContinue
    } catch {}
}

Write-SyncLog "=== Veloce Real-Time Git Watcher Started (Interval: ${IntervalSeconds}s) ==="

try {
    while ($true) {
        Start-Sleep -Seconds $IntervalSeconds
        
        $status = & git status --porcelain 2>&1
        $realChanges = @($status | Where-Object { $_ -notmatch 'git-watch-sync\.log' -and $_.Trim() -ne '' })
        
        if ($realChanges.Count -gt 0) {
            Write-SyncLog "Change detected ($($realChanges.Count) items). Debouncing 2s..."
            Start-Sleep -Seconds 2
            
            # 1. Pull latest from remote
            & git pull --rebase origin main 2>&1 | Out-Null
            
            # 2. Stage all
            & git add -A
            
            # 3. Commit
            $timestamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
            $commitMsg = "auto: real-time sync $timestamp"
            & git commit -m $commitMsg 2>&1 | Out-Null
            
            # 4. Push
            $pushOut = & git push origin main 2>&1
            if ($LASTEXITCODE -eq 0) {
                Write-SyncLog "Real-time Push SUCCESS ($commitMsg)"
            } else {
                Write-SyncLog "Push notice: $($pushOut -join ' ')"
            }
        }
    }
} finally {
    if ($mutex) {
        $mutex.ReleaseMutex()
        $mutex.Dispose()
    }
}
