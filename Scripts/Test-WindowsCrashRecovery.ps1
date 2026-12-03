param(
    [ValidateSet('en-US', 'ko-KR')] [string]$Language = 'en-US',
    [ValidateSet('Dark', 'Light')] [string]$Theme = 'Dark'
)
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
$gameRoot = New-Item -ItemType Directory -Force (Join-Path $env:RUNNER_TEMP 'veloce-crash-recovery')
$appData = New-Item -ItemType Directory -Force (Join-Path $env:LOCALAPPDATA Veloce)
$exe = (Resolve-Path 'Source/Veloce.App/bin/Release/net10.0-windows/Veloce.exe').Path
$gameBar = 'HKCU:\Software\Microsoft\GameBar'
$modeProperty = 'AllowAutoGameMode'
$high = [guid]::NewGuid().ToString()
$fixturePlan = 'Veloce disposable experiment'
$balanced = '381b4222-f694-41f0-9685-ff5bb260df2e'
$createdScheme = $false
$app = $null
$game = $null
$report = [ordered]@{ status='failed'; language=$Language; theme=$Theme; game='OpenTTD 15.3'; phases=[ordered]@{} }

function Get-PowerPlan {
    $active = powercfg /getactivescheme | Out-String
    if ($active -notmatch '[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}') { throw "Invalid active plan: $active" }
    return $Matches[0].ToLowerInvariant()
}

function Read-Settings {
    return [ordered]@{ powerPlan=(Get-PowerPlan); gameMode=(Get-ItemProperty -Path $gameBar -Name $modeProperty -ErrorAction SilentlyContinue).$modeProperty
        systemResponsiveness=(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile' -Name SystemResponsiveness -ErrorAction SilentlyContinue).SystemResponsiveness }
}

function Wait-For($label, [scriptblock]$condition, $seconds=35) {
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

function Find-Button($window, [string[]]$names) {
    $walker = [Windows.Automation.TreeWalker]::ControlViewWalker
    foreach ($name in $names) {
        $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $name)
        $element = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
        while ($element -and !$element.Equals($window)) {
            $pattern = $null
            if ($element.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
                return $pattern
            }
            $element = $walker.GetParent($element)
        }
    }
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

function Read-Session {
    Get-ChildItem (Join-Path $appData.FullName Snapshots) -Filter '*.json' -ErrorAction SilentlyContinue |
        ForEach-Object {
            $stream = [IO.File]::Open($_.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read,
                [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
            $reader = New-Object IO.StreamReader $stream
            try { $reader.ReadToEnd() | ConvertFrom-Json }
            finally { $reader.Dispose() }
        } |
        Where-Object { $_.GameName -eq 'OpenTTD' -and $_.GameSession }
}

$originalPower = Get-PowerPlan
try {
    $testGame = Get-WindowsTestGame $gameRoot.FullName
    $gameExe = $testGame.FullName
    $gameDir = $testGame.DirectoryName
    powercfg /duplicatescheme $balanced $high
    if ($LASTEXITCODE -ne 0) { throw 'Could not provision a disposable power scheme.' }
    $createdScheme = $true
    powercfg /changename $high $fixturePlan
    if ($LASTEXITCODE -ne 0) { throw 'Could not name the disposable scheme.' }
    powercfg /setactive $balanced
    if ($LASTEXITCODE -ne 0) { throw 'Could not establish the Balanced baseline.' }
    $report.phases.before = Read-Settings

    @{ Language=$Language; Theme=$Theme; EnableAutoBoost=$true; EnableAutoRestore=$true; EnableNotifications=$false;
       EnableRegistryOptimization=$false; EnableCoreParkingOptimization=$false; EnableTimerResolutionOptimization=$false;
       EnableProcessPriorityOptimization=$false; EnableGameModeOptimization=$true } |
        ConvertTo-Json | Set-Content (Join-Path $appData.FullName 'config.json') -Encoding ASCII
    ConvertTo-Json -InputObject @(@{ Id='real-openttd'; Name='OpenTTD'; ProcessName='openttd'; ExecutablePath=$gameExe;
        AutoBoost=$true; AutoRestore=$true; IsEnabled=$true; ProfileType=2; PowerPlanGuid=$high }) |
        Set-Content (Join-Path $appData.FullName 'games.json') -Encoding ASCII

    $app = Start-Process $exe -WorkingDirectory (Split-Path $exe) -PassThru
    $window = Wait-For 'Veloce normal UI' { Get-AppWindow }
    Start-Sleep -Seconds 6
    $game = Start-Process $gameExe -WorkingDirectory $gameDir -ArgumentList '-v', 'win32', '-s', 'null', '-m', 'null', '-g' -PassThru
    $report.gameWindowTitle = Wait-For 'OpenTTD game window' {
        $game.Refresh()
        if ($game.HasExited) { throw "OpenTTD exited: $($game.ExitCode)" }
        if ($game.MainWindowTitle -like '*OpenTTD*') { $game.MainWindowTitle }
    }
    Press-Enter (Wait-For 'Performance navigation' { Find-ById $window 'Navigation.Performance' })
    $targetSelector = Wait-For 'capture target selector' { Find-ById $window 'Performance.CaptureTarget' }
    $null = Wait-For 'game detection' {
        $targetSelector.GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection().Length -eq 1
    }
    if ((Get-PowerPlan) -ne $balanced) { throw 'Game start changed the baseline before consent.' }
    Press-Enter (Wait-For 'power plan list' { Find-ById $window 'Performance.PowerPlanList' })
    $selector = Wait-For 'power plan selector' { Find-ById $window 'Performance.PowerPlan' }
    $dropdown = $selector.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $dropdown.Expand()
    $choice = Wait-For 'disposable power plan option' {
        Find-ById $selector $high
    }
    $choice.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $dropdown.Collapse()
    Press-Enter (Wait-For 'review power plan button' { Find-ById $window 'Performance.PowerPlanApply' })
    $consent = Wait-For 'power plan consent' {
        $root = [Windows.Automation.AutomationElement]::RootElement
        $process = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $app.Id)
        foreach ($dialog in $root.FindAll([Windows.Automation.TreeScope]::Children, $process)) {
            if ($dialog.Current.Name -in @('Review power plan change', '전원 계획 변경 검토')) { return Find-Button $dialog @('Yes') }
        }
        return Find-Button $window @('Yes')
    }
    if ((Get-PowerPlan) -ne $balanced) { throw 'Preview changed the active power plan.' }
    $consent.Invoke()
    $beforeEnd = Wait-For 'verified experiment snapshot' {
        if ((Get-PowerPlan) -ne $high) { return }
        Read-Session | Where-Object {
            $_.IsActive -and $_.IsPowerPlanExperiment -and $_.Items.Count -eq 1 -and
                $_.Items[0].Category -eq 'PowerPlan' -and $_.Items[0].AfterActualValue -eq $high
        } | Select-Object -First 1
    }
    $report.phases.during = Read-Settings
    foreach ($key in @('gameMode','systemResponsiveness')) {
        if ($report.phases.during[$key] -ne $report.phases.before[$key]) { throw "Unrelated setting changed: $key" }
    }
    Start-Sleep -Seconds 10
    $game.Refresh()
    if ($game.HasExited -or -not $game.Responding) { throw 'OpenTTD did not stay responsive during the game.' }
    Capture 'during-game.png'

    # Kill Veloce first so the game-exit handler cannot run in the original process.
    Stop-Process -Id $app.Id -Force
    if (!$app.WaitForExit(10000)) { throw 'The original Veloce process did not exit.' }
    Stop-Process -Id $game.Id -Force
    if (!$game.WaitForExit(10000)) { throw 'The test game did not exit.' }
    $report.phases.afterKill = Read-Settings
    if ($report.phases.afterKill.powerPlan -ne $report.phases.during.powerPlan -or
        $report.phases.afterKill.gameMode -ne $report.phases.during.gameMode) {
        throw 'The changes did not survive the unclean exit, so recovery cannot be verified.'
    }

    $app = Start-Process $exe -WorkingDirectory (Split-Path $exe) -PassThru
    $window = Wait-For 'Veloce restart' { Get-AppWindow }
    $null = Wait-For 'unfinished session warning in the dashboard' {
        if ((Get-Names $window) -match '크래시 복구 필요|Crash Recovery Required') { return $true }
    }
    $report.warningOnRestart = $true
    $window.SetFocus()
    Capture 'recovery-required.png'
    $restore = Wait-For 'system restore action' { Find-Button $window @('시스템 복원', 'Restore System') }
    $restore.Invoke()
    $confirm = Wait-For 'restore confirmation' {
        $root = [Windows.Automation.AutomationElement]::RootElement
        $process = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $app.Id)
        $windows = $root.FindAll([Windows.Automation.TreeScope]::Children, $process)
        foreach ($candidate in $windows) {
            if ($candidate.Current.Name -match '작업을 진행할까요|Continue with this action') {
                return Find-Button $candidate @('계속', 'Continue')
            }
        }
        return Find-Button $window @('계속', 'Continue')
    }
    $confirm.Invoke()
    $completed = Wait-For 'interrupted snapshot restored' {
        Read-Session | Where-Object { $_.Id -eq $beforeEnd.Id -and $_.IsRestored -and !$_.IsActive } |
            Select-Object -First 1
    }
    $report.phases.afterRecovery = Read-Settings
    foreach ($key in $report.phases.before.Keys) {
        if ($report.phases.before[$key] -ne $report.phases.afterRecovery[$key]) {
            throw "Setting did not return to baseline: $key"
        }
    }
    if (@(Read-Session).Count -ne 1) { throw 'Expected exactly the original interrupted session' }
    if ($completed.GameSession.EndedAt) { throw 'An interrupted session should not acquire a fabricated game exit time.' }
    $report.snapshotId = $completed.Id
    $report.sessionId = $completed.GameSession.Id
    $completed | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $results.FullName 'snapshot.json') -Encoding UTF8
    Capture 'recovered.png'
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
    if ($game -and !$game.HasExited) { Stop-Process -Id $game.Id -ErrorAction SilentlyContinue }
    if ($app -and !$app.HasExited) { Stop-Process -Id $app.Id -ErrorAction SilentlyContinue }
    powercfg /setactive $originalPower
    if ($createdScheme) { powercfg /delete $high }
    $logs = Join-Path $appData.FullName Logs
    if (Test-Path $logs) { Copy-Item $logs (Join-Path $results.FullName Logs) -Recurse }
    $report | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $results.FullName 'crash-recovery-report.json') -Encoding UTF8
}
