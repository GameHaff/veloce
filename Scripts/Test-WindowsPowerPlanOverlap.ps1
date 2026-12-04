$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'This test requires a disposable GitHub-hosted Windows runner.'
}
. "$PSScriptRoot/Get-WindowsTestGame.ps1"
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$results = New-Item -ItemType Directory -Force WindowsIntegrationResults
$gameRoot = New-Item -ItemType Directory -Force (Join-Path $env:RUNNER_TEMP 'veloce-power-overlap')
$appData = New-Item -ItemType Directory -Force (Join-Path $env:LOCALAPPDATA Veloce)
$exe = (Resolve-Path 'Source/Veloce.App/bin/Release/net10.0-windows/Veloce.exe').Path
$gameBar = 'HKCU:\Software\Microsoft\GameBar'
$modeProperty = 'AllowAutoGameMode'
$high = [guid]::NewGuid().ToString()
$fixturePlan = 'Veloce disposable experiment'
$balanced = '381b4222-f694-41f0-9685-ff5bb260df2e'
$createdScheme = $false
$app = $null
$game1 = $null
$game2 = $null
$report = [ordered]@{ status='failed'; scenario='two-game power plan overlap'; language='en-US'; theme='Dark'; phases=[ordered]@{} }

function Get-PowerPlan {
    $active = powercfg /getactivescheme | Out-String
    if ($active -notmatch '[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}') { throw "Invalid active plan: $active" }
    return $Matches[0].ToLowerInvariant()
}

function Read-Settings {
    return [ordered]@{ powerPlan=(Get-PowerPlan); gameMode=(Get-ItemProperty -Path $gameBar -Name $modeProperty -ErrorAction SilentlyContinue).$modeProperty
        systemResponsiveness=(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile' -Name SystemResponsiveness -ErrorAction SilentlyContinue).SystemResponsiveness }
}

function Wait-For($label, [scriptblock]$condition, $seconds=45) {
    $end = (Get-Date).AddSeconds($seconds)
    do {
        $result = & $condition
        if ($result) { return $result }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $end)
    throw "Timed out waiting for $label"
}

function Get-AppWindow {
    $app.Refresh()
    if ($app.HasExited) { throw "Veloce exited: $($app.ExitCode)" }
    if ($app.MainWindowHandle -ne [IntPtr]::Zero) {
        return [Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    }
}

function Get-Names($window) {
    $window.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) |
        ForEach-Object { $_.Current.Name } | Where-Object { $_ }
}

function Find-ById($parent, [string]$id) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    $parent.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

function Press-Enter($element) {
    $shell = New-Object -ComObject WScript.Shell
    if (!$shell.AppActivate($app.Id)) { throw 'Could not activate Veloce before keyboard input.' }
    $element.SetFocus()
    [Windows.Forms.SendKeys]::SendWait('{ENTER}')
}

function Capture($filename) {
    try {
        $screen = [Windows.Forms.SystemInformation]::VirtualScreen
        $bitmap = [Drawing.Bitmap]::new($screen.Width, $screen.Height)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.CopyFromScreen($screen.Location, [Drawing.Point]::Empty, $screen.Size)
            $bitmap.Save((Join-Path $results.FullName $filename), [Drawing.Imaging.ImageFormat]::Png)
        } finally { $graphics.Dispose(); $bitmap.Dispose() }
    } catch { Write-Warning "Screenshot unavailable: $_" }
}

function Read-Snapshots {
    Get-ChildItem (Join-Path $appData.FullName Snapshots) -Filter '*.json' -ErrorAction SilentlyContinue |
        ForEach-Object {
            $stream = [IO.File]::Open($_.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read,
                [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
            $reader = New-Object IO.StreamReader $stream
            try { $reader.ReadToEnd() | ConvertFrom-Json }
            finally { $reader.Dispose() }
        }
}

function Read-Experiment {
    Read-Snapshots | Where-Object { $_.IsPowerPlanExperiment } | Select-Object -First 1
}

$originalPower = Get-PowerPlan
try {
    $testGame = Get-WindowsTestGame $gameRoot.FullName
    $game1Exe = $testGame.FullName
    $game1Dir = $testGame.DirectoryName
    # A second, distinct game: a renamed copy, so the two process names differ.
    $game2Dir = Join-Path $env:RUNNER_TEMP 'veloce-power-overlap-two'
    Copy-Item $game1Dir $game2Dir -Recurse -Force
    $game2Exe = Join-Path $game2Dir 'openttd2.exe'
    Move-Item (Join-Path $game2Dir 'openttd.exe') $game2Exe -Force

    powercfg /duplicatescheme $balanced $high
    if ($LASTEXITCODE -ne 0) { throw 'Could not provision a disposable power scheme.' }
    $createdScheme = $true
    powercfg /changename $high $fixturePlan
    if ($LASTEXITCODE -ne 0) { throw 'Could not name the disposable scheme.' }
    powercfg /setactive $balanced
    if ($LASTEXITCODE -ne 0) { throw 'Could not establish the Balanced baseline.' }
    $report.phases.before = Read-Settings

    @{ Language='en-US'; Theme='Dark'; EnableAutoBoost=$true; EnableAutoRestore=$true; EnableNotifications=$false;
       EnableRegistryOptimization=$false; EnableCoreParkingOptimization=$false; EnableTimerResolutionOptimization=$false;
       EnableProcessPriorityOptimization=$false; EnableGameModeOptimization=$true } |
        ConvertTo-Json | Set-Content (Join-Path $appData.FullName 'config.json') -Encoding ASCII
    ConvertTo-Json -InputObject @(
        @{ Id='overlap-one'; Name='Overlap One'; ProcessName='openttd'; ExecutablePath=$game1Exe;
           AutoBoost=$true; AutoRestore=$true; IsEnabled=$true; ProfileType=2; PowerPlanGuid=$high },
        @{ Id='overlap-two'; Name='Overlap Two'; ProcessName='openttd2'; ExecutablePath=$game2Exe;
           AutoBoost=$true; AutoRestore=$true; IsEnabled=$true; ProfileType=2; PowerPlanGuid='unchanged' }) |
        Set-Content (Join-Path $appData.FullName 'games.json') -Encoding ASCII

    $app = Start-Process $exe -WorkingDirectory (Split-Path $exe) -PassThru
    $window = Wait-For 'Veloce normal UI' { Get-AppWindow }
    Start-Sleep -Seconds 6
    $game1 = Start-Process $game1Exe -WorkingDirectory $game1Dir -ArgumentList '-v', 'win32', '-s', 'null', '-m', 'null', '-g' -PassThru
    $report.game1WindowTitle = Wait-For 'first game window' {
        $game1.Refresh()
        if ($game1.HasExited) { throw "First game exited: $($game1.ExitCode)" }
        if ($game1.MainWindowTitle -like '*OpenTTD*') { $game1.MainWindowTitle }
    }
    Press-Enter (Wait-For 'Performance navigation' { Find-ById $window 'Navigation.Performance' })
    $targetSelector = Wait-For 'capture target selector' { Find-ById $window 'Performance.CaptureTarget' }
    $null = Wait-For 'first game detection' {
        $targetSelector.GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection().Length -eq 1
    }
    if ((Get-PowerPlan) -ne $balanced) { throw 'Game start changed the baseline before consent.' }
    Press-Enter (Wait-For 'power plan list' { Find-ById $window 'Performance.PowerPlanList' })
    $selector = Wait-For 'power plan selector' { Find-ById $window 'Performance.PowerPlan' }
    $dropdown = $selector.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $dropdown.Expand()
    $choice = Wait-For 'disposable power plan option' { Find-ById $selector $high }
    $choice.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $dropdown.Collapse()
    Press-Enter (Wait-For 'review power plan button' { Find-ById $window 'Performance.PowerPlanApply' })
    $consent = Wait-For 'power plan consent' {
        $button = Find-ById $window 'Performance.PowerPlanConfirm'
        if ($button -and $button.Current.IsEnabled) { $button }
    }
    if ((Get-PowerPlan) -ne $balanced) { throw 'Preview changed the active power plan.' }
    Press-Enter $consent
    $experiment = Wait-For 'verified experiment snapshot' {
        if ((Get-PowerPlan) -ne $high) { return }
        Read-Experiment | Where-Object {
            $_.IsActive -and $_.Items.Count -eq 1 -and
                $_.Items[0].Category -eq 'PowerPlan' -and $_.Items[0].AfterActualValue -eq $high
        } | Select-Object -First 1
    }
    $report.phases.duringOne = Read-Settings

    # The second game joins while the first is still running.
    $game2 = Start-Process $game2Exe -WorkingDirectory $game2Dir -ArgumentList '-v', 'win32', '-s', 'null', '-m', 'null', '-g' -PassThru
    # A session snapshot is only materialized when a boost is applied to that session or
    # the game exits, so registration of the second game is observed through the app's
    # own detection log instead of the snapshot store.
    $null = Wait-For 'second game session' {
        $log = Get-ChildItem (Join-Path $appData.FullName 'Logs') -Filter 'veloce_*.log' -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if (!$log) { return }
        $stream = [IO.File]::Open($log.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read,
            [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
        $reader = New-Object IO.StreamReader $stream
        try { if ($reader.ReadToEnd() -match "Game detected: 'Overlap Two'") { $true } }
        finally { $reader.Dispose() }
    }
    Start-Sleep -Seconds 3
    if ((Get-PowerPlan) -ne $high) { throw 'The shared plan changed when the second game started.' }
    $report.phases.duringOverlap = Read-Settings
    Capture 'during-overlap.png'

    # Pressing Restore during the overlap must defer, not revert the shared plan.
    Press-Enter (Wait-For 'restore power plan button' { Find-ById $window 'Performance.PowerPlanRestore' })
    Start-Sleep -Seconds 5
    if ((Get-PowerPlan) -ne $high) { throw 'Restore reverted the shared plan while two games were running.' }
    if ((Read-Experiment).IsRestored) { throw 'The experiment snapshot was marked restored during the overlap.' }
    $report.phases.afterRestorePressed = Read-Settings

    # The first game exits; the plan must stay because one game is still running.
    Stop-Process -Id $game1.Id -Force
    if (!$game1.WaitForExit(10000)) { throw 'The first game did not exit.' }
    $null = Wait-For 'first game exit processed' {
        $snapshot = Read-Experiment
        if ($snapshot -and $snapshot.GameSession -and $snapshot.GameSession.EndedAt) { $snapshot }
    }
    Start-Sleep -Seconds 5
    if ((Get-PowerPlan) -ne $high) { throw 'The plan reverted before the last game exited.' }
    if ((Read-Experiment).IsRestored) { throw 'The experiment snapshot was restored before the last game exited.' }
    $report.phases.afterFirstExit = Read-Settings

    # The last game exits; the deferred restore must now return the original plan.
    Stop-Process -Id $game2.Id -Force
    if (!$game2.WaitForExit(10000)) { throw 'The second game did not exit.' }
    $null = Wait-For 'deferred restore after the last game' {
        if ((Get-PowerPlan) -eq $balanced) { $true }
    }
    $restored = Wait-For 'experiment snapshot restored' {
        Read-Experiment | Where-Object { $_.IsRestored } | Select-Object -First 1
    }
    $report.phases.afterLastExit = Read-Settings
    foreach ($key in $report.phases.before.Keys) {
        if ($report.phases.before[$key] -ne $report.phases.afterLastExit[$key]) {
            throw "Setting did not return to baseline: $key"
        }
    }
    $report.snapshotId = $restored.Id
    $restored | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $results.FullName 'snapshot.json') -Encoding UTF8
    Capture 'after-last-exit.png'
    $report.status = 'passed'
} catch {
    $report.error = $_.Exception.Message
    Write-Host ("::error::" + ($report.error -replace '[\r\n]+', ' '))
    Capture 'failure.png'
    if ($app -and !$app.HasExited -and $app.MainWindowHandle -ne [IntPtr]::Zero) {
        Get-Names (Get-AppWindow) | Set-Content (Join-Path $results.FullName 'failure-ui.txt') -Encoding UTF8
    }
    throw
} finally {
    if ($game2 -and !$game2.HasExited) { Stop-Process -Id $game2.Id -ErrorAction SilentlyContinue }
    if ($game1 -and !$game1.HasExited) { Stop-Process -Id $game1.Id -ErrorAction SilentlyContinue }
    if ($app -and !$app.HasExited) { Stop-Process -Id $app.Id -ErrorAction SilentlyContinue }
    powercfg /setactive $originalPower
    if ($createdScheme) { powercfg /delete $high }
    $logs = Join-Path $appData.FullName Logs
    if (Test-Path $logs) { Copy-Item $logs (Join-Path $results.FullName Logs) -Recurse }
    $report | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $results.FullName 'power-overlap-report.json') -Encoding UTF8
}
