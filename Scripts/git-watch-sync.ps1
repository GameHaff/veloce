# Veloce Legacy Git Change Watcher (detection only)
[CmdletBinding()]
param (
    [string]$RepoPath = "",
    [ValidateRange(1, 86400)]
    [int]$IntervalSeconds = 2,
    [switch]$Once
)

if ([string]::IsNullOrWhiteSpace($RepoPath)) {
    $RepoPath = if ($PSScriptRoot) {
        Join-Path $PSScriptRoot ".."
    } else {
        (Get-Location).Path
    }
}

$resolvedRepoPath = (Resolve-Path -LiteralPath $RepoPath -ErrorAction Stop).ProviderPath
Get-Command git -CommandType Application -ErrorAction Stop | Out-Null
$insideWorkTree = & git --no-optional-locks -C $resolvedRepoPath rev-parse --is-inside-work-tree 2>&1
if ($LASTEXITCODE -ne 0 -or "$insideWorkTree" -ne "true") {
    throw "RepoPath must be inside a Git working tree: $resolvedRepoPath"
}

Write-Warning @"
This legacy watcher is detection-only. It does not pull, stage, commit, or push.
Use the validated Codex workflow in Docs/DEVELOPMENT_SETUP.md for repository changes.
"@

$lastStatus = $null
while ($true) {
    # Disable Git's optional index refresh writes as well as explicit mutations.
    $status = (& git --no-optional-locks -C $resolvedRepoPath status --porcelain=v1 --untracked-files=all 2>&1) -join "`n"
    if ($LASTEXITCODE -ne 0) {
        throw "git status failed: $status"
    }

    if ($status -ne $lastStatus) {
        $timestamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
        if ([string]::IsNullOrWhiteSpace($status)) {
            Write-Host "[$timestamp] Working tree is clean." -ForegroundColor DarkGray
        } else {
            Write-Host "[$timestamp] Changes detected (no Git write performed):" -ForegroundColor Yellow
            Write-Host $status
        }
        $lastStatus = $status
    }

    if ($Once) { break }
    Start-Sleep -Seconds $IntervalSeconds
}
