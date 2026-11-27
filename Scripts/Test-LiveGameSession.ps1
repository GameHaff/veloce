$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$results = New-Item -ItemType Directory -Force LiveGameResults
$gameRoot = New-Item -ItemType Directory -Force (Join-Path $env:RUNNER_TEMP 'live-game')
$appData = New-Item -ItemType Directory -Force (Join-Path $env:LOCALAPPDATA Veloce)
$exe = (Resolve-Path 'Source/Veloce.App/bin/Release/net8.0-windows/Veloce.exe').Path
$gameBar = 'HKCU:\Software\Microsoft\GameBar'
$modeProperty = 'AllowAutoGameMode'
$oldMode = Get-ItemProperty -Path $gameBar -Name $modeProperty -ErrorAction SilentlyContinue
$high = '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c'
$balanced = '381b4222-f694-41f0-9685-ff5bb260df2e'
$createdScheme = $false
$app = $null
$game = $null
$report = [ordered]@{ status='failed'; game='OpenTTD 15.3'; phases=[ordered]@{} }

function Get-PowerPlan {
    $active = powercfg /getactivescheme | Out-String
    if ($active -notmatch '[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}') { throw "Invalid active plan: $active" }
    return $Matches[0].ToLowerInvariant()
}

function Read-Settings {
    return [ordered]@{ powerPlan=(Get-PowerPlan); gameMode=(Get-ItemProperty -Path $gameBar -Name $modeProperty).$modeProperty
        systemResponsiveness=(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile' -Name SystemResponsiveness -ErrorAction SilentlyContinue).SystemResponsiveness }
}

function Fetch-Archive($url, $path, $hash) {
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $path -TimeoutSec 40
    if ((Get-FileHash $path -Algorithm SHA256).Hash -ne $hash) { throw "Unexpected archive checksum: $url" }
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

function Find-Button($window, $name) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $name)
    $candidate = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
    if ($candidate -and $candidate.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$script:invoke)) {
        return $script:invoke
    }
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
        ForEach-Object { Get-Content $_.FullName -Raw | ConvertFrom-Json } |
        Where-Object { $_.GameName -eq 'OpenTTD' -and $_.GameSession }
}

$originalPower = Get-PowerPlan
try {
    $ttdZip = Join-Path $gameRoot.FullName 'openttd.zip'
    $gfxZip = Join-Path $gameRoot.FullName 'opengfx.zip'
    Fetch-Archive 'https://cdn.openttd.org/openttd-releases/15.3/openttd-15.3-windows-win64.zip' $ttdZip '61c0a6a43d81008c7ff4330fb56351bbf66a980cdad041f1d0e08b51f2eeb34c'
    Fetch-Archive 'https://cdn.openttd.org/opengfx-releases/8.0/opengfx-8.0-all.zip' $gfxZip '43a0c1dabf39cb865394f3a6cc36d4da5c10ecfaaf55652043104806810903be'
    Expand-Archive $ttdZip $gameRoot.FullName
    Expand-Archive $gfxZip $gameRoot.FullName
    $gameExe = (Get-ChildItem $gameRoot.FullName -Recurse -Filter openttd.exe | Select-Object -First 1).FullName
    $gameDir = Split-Path $gameExe
    Copy-Item (Join-Path $gameRoot.FullName 'opengfx-8.0.tar') (Join-Path $gameDir 'baseset')
    if ((powercfg /list | Out-String) -notmatch $high) {
        powercfg /duplicatescheme $high $high
        if ($LASTEXITCODE -ne 0) { throw 'Could not provision the high performance power scheme.' }
        $createdScheme = $true
    }
    powercfg /setactive $balanced
    if ($LASTEXITCODE -ne 0) { throw 'Could not establish the Balanced baseline.' }
    if (-not (Test-Path $gameBar)) { New-Item -Path $gameBar -Force | Out-Null }
    New-ItemProperty -Path $gameBar -Name $modeProperty -PropertyType DWord -Value 0 -Force | Out-Null
    $report.phases.before = Read-Settings

    @{ Language='en-US'; EnableAutoBoost=$true; EnableAutoRestore=$true; EnableNotifications=$false;
       EnableRegistryOptimization=$false; EnableCoreParkingOptimization=$false; EnableTimerResolutionOptimization=$false;
       EnableProcessPriorityOptimization=$false; EnableGameModeOptimization=$true } |
        ConvertTo-Json | Set-Content (Join-Path $appData.FullName 'config.json') -Encoding ASCII
    ConvertTo-Json -InputObject @(@{ Id='real-openttd'; Name='OpenTTD'; ProcessName='openttd'; ExecutablePath=$gameExe;
        AutoBoost=$true; AutoRestore=$true; IsEnabled=$true; ProfileType=2 }) |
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
    $beforeEnd = Wait-For 'verified snapshot in game' {
        Read-Session | Where-Object {
            $_.IsActive -and ($_.Items | Where-Object { $_.Category -eq 'GameMode' -and $_.IsMutated })
        } | Select-Object -First 1
    }
    $report.phases.during = Read-Settings
    if ($report.phases.during.gameMode -ne 1 -or $report.phases.during.powerPlan -eq $report.phases.before.powerPlan) {
        throw 'Windows did not expose the expected changes during play.'
    }
    if ($report.phases.during.systemResponsiveness -ne $report.phases.before.systemResponsiveness -or
        ($beforeEnd.Items | Where-Object { $_.Category -eq 'Registry' })) {
        throw 'Disabled registry optimizer ran.'
    }
    Start-Sleep -Seconds 10
    $game.Refresh()
    if ($game.HasExited -or -not $game.Responding) { throw 'OpenTTD did not stay responsive during the game.' }
    Capture 'during-game.png'

    $report.exitMethod = 'window-close'
    [void]$game.CloseMainWindow()
    if (-not $game.WaitForExit(4500)) {
        $report.exitMethod = 'window-close-confirmed'
        $wshell = New-Object -ComObject WScript.Shell
        if ($wshell.AppActivate($game.Id)) { $wshell.SendKeys('{ENTER}') }
    }
    if (-not $game.WaitForExit(4500)) {
        $report.exitMethod = 'stop-process'
        Stop-Process -Id $game.Id
        $game.WaitForExit()
    }
    $completed = Wait-For 'same session restored on exit' {
        Read-Session | Where-Object { $_.Id -eq $beforeEnd.Id -and $_.GameSession.EndedAt -and $_.IsRestored } |
            Select-Object -First 1
    }
    $report.phases.after = Read-Settings
    foreach ($key in $report.phases.before.Keys) {
        if ($report.phases.before[$key] -ne $report.phases.after[$key]) { throw "Setting did not return to baseline: $key" }
    }
    if (@(Read-Session).Count -ne 1) { throw 'Expected exactly one game session' }
    $report.snapshotId = $completed.Id
    $report.sessionId = $completed.GameSession.Id
    $completed | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $results.FullName 'snapshot.json') -Encoding UTF8
    $window = Get-AppWindow
    $names = Wait-For 'dashboard restored session label' {
        $all = @(Get-Names $window)
        if ($all -match 'OpenTTD.*변경 2건.*복원 완료') { return ,$all }
    }
    if (-not ($names -match "\[$($completed.GameSession.Id)\].*OpenTTD.*변경 2건.*복원 완료")) {
        throw 'Recent activity does not match the completed session'
    }
    $names | Set-Content (Join-Path $results.FullName 'dashboard-ui.txt') -Encoding UTF8
    $window.SetFocus()
    Capture 'restored-dashboard.png'
    Stop-Process -Id $app.Id
    $app.WaitForExit()
    $app = Start-Process $exe -WorkingDirectory (Split-Path $exe) -PassThru
    $window = Wait-For 'Veloce restart' { Get-AppWindow }
    $restarted = Wait-For 'same session displayed after restart' {
        $all = @(Get-Names $window)
        if ($all -match 'OpenTTD.*변경 2건.*복원 완료') { return ,$all }
    }
    $restarted | Set-Content (Join-Path $results.FullName 'restarted-ui.txt') -Encoding UTF8
    $report.dashboardAfterRestart = $true
    $script:invoke = $null
    $button = Find-Button $window '세션 상세 보기'
    if (-not $button) { throw 'Session detail button unavailable' }
    $button.Invoke()
    $details = Wait-For 'session detail and restored item statuses' {
        $all = @(Get-Names $window)
        if (($all -contains 'AllowAutoGameMode') -and ($all -contains 'ActivePowerScheme') -and
            @($all -match '복원 완료 또는 더 이상 적용되지 않음').Count -ge 2) { return ,$all }
    }
    $details | Set-Content (Join-Path $results.FullName 'snapshot-ui.txt') -Encoding UTF8
    Capture 'snapshot-details.png'
    $report.status = 'passed'
} catch {
    $report.error = $_.Exception.Message
    Capture 'failure.png'
    if ($app -and !$app.HasExited) { Get-Names (Get-AppWindow) | Set-Content (Join-Path $results.FullName 'failure-ui.txt') -Encoding UTF8 }
    throw
} finally {
    if ($game -and !$game.HasExited) { Stop-Process -Id $game.Id -ErrorAction SilentlyContinue }
    if ($app -and !$app.HasExited) { Stop-Process -Id $app.Id -ErrorAction SilentlyContinue }
    powercfg /setactive $originalPower
    if ($createdScheme) { powercfg /delete $high }
    if ($null -eq $oldMode) { Remove-ItemProperty $gameBar -Name $modeProperty -ErrorAction SilentlyContinue }
    else { Set-ItemProperty $gameBar -Name $modeProperty -Value $oldMode.$modeProperty }
    $logs = Join-Path $appData.FullName Logs
    if (Test-Path $logs) { Copy-Item $logs (Join-Path $results.FullName Logs) -Recurse }
    $report | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $results.FullName 'report.json') -Encoding UTF8
}
