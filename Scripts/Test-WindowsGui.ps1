param(
    [string]$Executable = 'Source/Veloce.App/bin/Release/net10.0-windows/Veloce.exe',
    [string]$OutputDirectory = 'GuiResults',
    [int]$StartupTimeoutSeconds = 60
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class VeloceTrayTest
{
    [StructLayout(LayoutKind.Sequential)]
    public struct IconIdentifier { public int Size; public IntPtr Window; public uint Id; public Guid Guid; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string className, string title);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    public static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr window, out Rect rectangle);
    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")]
    public static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extraInfo);
    [DllImport("shell32.dll")]
    public static extern int Shell_NotifyIconGetRect(ref IconIdentifier icon, out Rect rectangle);
}
'@

$exePath = (Resolve-Path $Executable).Path
$outputPath = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $outputPath | Out-Null
$logPath = Join-Path $env:LOCALAPPDATA 'Veloce/Logs'
$startedAt = Get-Date
$app = $null
$probe = $null
$profilesPath = Join-Path $env:LOCALAPPDATA 'Veloce/games.json'
$originalProfiles = $null
$probeProfileWritten = $false
$probeSnapshot = $null
$report = [ordered]@{ status = 'failed'; mode = 'safe-mode'; startedAt = $startedAt.ToString('o') }

function Save-DesktopScreenshot([string]$name = 'desktop.png') {
    $screen = [Windows.Forms.SystemInformation]::VirtualScreen
    $bitmap = [Drawing.Bitmap]::new($screen.Width, $screen.Height)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($screen.Location, [Drawing.Point]::Empty, $screen.Size)
        $bitmap.Save((Join-Path $outputPath $name), [Drawing.Imaging.ImageFormat]::Png)
    } finally { $graphics.Dispose(); $bitmap.Dispose() }
}

function Find-Element([string]$id) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

function Open-Page([string]$id) {
    $page = Find-Element $id
    if ($null -eq $page) { throw "Could not find navigation control: $id" }
    $page.SetFocus()
    [Windows.Forms.SendKeys]::SendWait('{ENTER}')
    $deadline = (Get-Date).AddSeconds(6)
    do {
        Start-Sleep -Milliseconds 250
        $title = Find-Element 'Navigation.PageTitle'
        if ($null -ne $title -and $title.Current.Name -eq $page.Current.Name) { return }
    } while ((Get-Date) -lt $deadline)
    throw "Keyboard action did not open $($page.Current.Name)."
}

function Open-TrayWindow([IntPtr]$tray) {
    # Send the standard version-4 shell keyboard activation notification.
    if (![VeloceTrayTest]::PostMessage($tray, 0x8001, [IntPtr]::Zero, [IntPtr]0x10401)) {
        throw 'Could not send the notification icon activation.'
    }
    $deadline = (Get-Date).AddSeconds(15)
    do {
        Start-Sleep -Milliseconds 250
        $app.Refresh()
    } while (!$app.HasExited -and ($app.MainWindowHandle -eq [IntPtr]::Zero -or [VeloceTrayTest]::IsIconic($app.MainWindowHandle)) -and (Get-Date) -lt $deadline)
    if ($app.HasExited -or $app.MainWindowTitle -ne 'Veloce - Gaming System Utility') {
        throw 'Activating the tray icon did not open the main window.'
    }
    $app.MainWindowHandle
}

function Assert-WindowUnloaded([IntPtr]$mainWindow, [string]$action) {
    $deadline = (Get-Date).AddSeconds(10)
    while (!$app.HasExited -and [VeloceTrayTest]::IsWindow($mainWindow) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 250
    }
    $app.Refresh()
    if ($app.HasExited -or [VeloceTrayTest]::IsWindow($mainWindow) -or $app.MainWindowHandle -ne [IntPtr]::Zero) {
        throw "$action did not unload the taskbar window and keep Veloce running."
    }
}

function Hide-TrayWindow([IntPtr]$tray, [IntPtr]$mainWindow, [bool]$exit = $false) {
    $menuPosition = [IntPtr](200 -bor (200 -shl 16))
    if (![VeloceTrayTest]::PostMessage($tray, 0x8001, $menuPosition, [IntPtr]0x1007B)) {
        throw 'Could not send the notification icon context-menu message.'
    }
    $deadline = (Get-Date).AddSeconds(10)
    $rectangle = New-Object VeloceTrayTest+Rect
    do {
        Start-Sleep -Milliseconds 250
        $menu = [VeloceTrayTest]::FindWindow('#32768', [NullString]::Value)
        $owner = [uint32]0
        if ($menu -ne [IntPtr]::Zero) {
            $null = [VeloceTrayTest]::GetWindowThreadProcessId($menu, [ref]$owner)
            if ($owner -eq $app.Id -and [VeloceTrayTest]::GetWindowRect($menu, [ref]$rectangle)) { break }
        }
    } while ((Get-Date) -lt $deadline)
    if ($owner -ne $app.Id -or $rectangle.Bottom -le $rectangle.Top) { throw 'The native tray menu did not appear.' }

    # The second and third menu items are Hide and Exit respectively.
    $y = if ($exit) { $rectangle.Top + ($rectangle.Bottom - $rectangle.Top) * 5 / 6 } else { ($rectangle.Top + $rectangle.Bottom) / 2 }
    $null = [VeloceTrayTest]::SetCursorPos([int](($rectangle.Left + $rectangle.Right) / 2), [int]$y)
    [VeloceTrayTest]::mouse_event(0x2, 0, 0, 0, [UIntPtr]::Zero)
    [VeloceTrayTest]::mouse_event(0x4, 0, 0, 0, [UIntPtr]::Zero)
    if ($exit) {
        if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw 'Tray Exit did not close Veloce cleanly.' }
        return
    }
    Assert-WindowUnloaded $mainWindow 'Hide to tray'
}

try {
    if (-not [Environment]::UserInteractive) { throw 'An interactive Windows desktop is required.' }
    $app = Start-Process -FilePath $exePath -ArgumentList '--safe-mode' -WorkingDirectory (Split-Path $exePath) -PassThru
    $report.processId = $app.Id
    $deadline = (Get-Date).AddSeconds($StartupTimeoutSeconds)
    $window = $null
    while ((Get-Date) -lt $deadline) {
        $app.Refresh()
        if ($app.HasExited) { throw "App exited before showing its window (exit code $($app.ExitCode))." }
        if ($app.MainWindowHandle -ne [IntPtr]::Zero) {
            $candidate = [Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
            if ($candidate.Current.Name -eq 'Veloce - Gaming System Utility' -and -not $candidate.Current.IsOffscreen) {
                $window = $candidate
                break
            }
        }
        Start-Sleep -Milliseconds 500
    }
    if ($null -eq $window) { throw 'The visible Veloce main window did not appear before the startup timeout.' }
    $window.SetFocus()
    Start-Sleep -Seconds 5
    $app.Refresh()
    if ($app.HasExited -or -not $app.Responding) { throw 'The app exited or stopped responding after opening its window.' }

    $elements = $window.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)
    $names = @($elements | ForEach-Object { $_.Current.Name } | Where-Object { $_ })
    $names | Set-Content (Join-Path $outputPath 'ui-elements.txt') -Encoding UTF8
    if ($names -notcontains 'VELOCE') { throw 'The main window did not expose its expected VELOCE header.' }
    if ($names.Count -lt 5) { throw 'The main window did not expose enough UI elements.' }
    $report.windowTitle = $window.Current.Name
    $report.uiElementCount = $elements.Count
    $bounds = $window.Current.BoundingRectangle
    $report.windowBounds = @{ x = $bounds.X; y = $bounds.Y; width = $bounds.Width; height = $bounds.Height }
    if ($bounds.Width -le 0 -or $bounds.Height -le 0) { throw 'The main window has empty bounds.' }
    Save-DesktopScreenshot

    Open-Page 'Navigation.Performance'
    $target = Find-Element 'Performance.CaptureTarget'
    if ($null -eq $target -or $target.Current.ControlType -ne [Windows.Automation.ControlType]::ComboBox) {
        throw 'The frame capture target selector is unavailable.'
    }
    $baseline = Find-Element 'Performance.SaveBaseline'
    if ($null -eq $baseline -or $baseline.Current.IsOffscreen -or $baseline.Current.IsEnabled -or
        $baseline.Current.BoundingRectangle.Width -le 0) {
        throw 'The performance page did not expose the disabled baseline button before a capture.'
    }
    $benchmark = Find-Element 'Performance.BoostBenchmark'
    if ($null -eq $benchmark) { throw 'The boost benchmark panel is unavailable.' }
    $benchmark.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Start-Sleep -Milliseconds 400
    if ($null -eq (Find-Element 'Performance.CaptureBenchmarkTrial')) { throw 'The boost benchmark controls did not open.' }
    Save-DesktopScreenshot 'performance.png'
    $report.performanceNavigation = 'passed'

    Open-Page 'Navigation.Snapshots'
    $history = Find-Element 'Snapshots.SessionHistory'
    if ($null -eq $history) { throw 'Game session history navigation is unavailable.' }
    $history.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 400
    if ($null -eq (Find-Element 'Snapshots.SessionHistoryList')) { throw 'Game session history did not open.' }
    $report.sessionHistoryNavigation = 'passed'

    Open-Page 'Navigation.Settings'
    $monitoring = Find-Element 'Monitoring.Mode'
    if ($null -eq $monitoring -or $monitoring.Current.ControlType -ne [Windows.Automation.ControlType]::ComboBox) {
        throw 'The monitoring mode selector is unavailable.'
    }
    $report.monitoringSettingsNavigation = 'passed'

    Open-Page 'Navigation.Games'
    $editProfile = Find-Element 'GameProfile.Edit'
    if ($null -eq $editProfile) { throw 'A seeded game is missing its profile editor action.' }
    $editProfile.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    $profileCondition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, 'GameProfile.Editor')
    $deadline = (Get-Date).AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 250
        $profileEditor = [Windows.Automation.AutomationElement]::RootElement.FindFirst(
            [Windows.Automation.TreeScope]::Children, $profileCondition)
        if ($null -eq $profileEditor) {
            $profileEditor = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $profileCondition)
        }
    } while ($null -eq $profileEditor -and (Get-Date) -lt $deadline)
    if ($null -eq $profileEditor) { throw 'The game profile editor did not open.' }
    $autoRestoreCondition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, 'GameProfile.AutoRestore')
    $autoRestore = $profileEditor.FindFirst([Windows.Automation.TreeScope]::Descendants, $autoRestoreCondition)
    if ($null -eq $autoRestore) { throw 'The game profile auto-restore toggle is unavailable.' }
    $autoRestore.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep -Milliseconds 250
    $previewCondition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::AutomationIdProperty, 'GameProfile.Preview')
    $preview = $profileEditor.FindFirst([Windows.Automation.TreeScope]::Descendants, $previewCondition)
    if ($null -eq $preview -or !$preview.Current.Name.Contains([string][char]0x2192)) {
        throw 'The game profile preview did not show the changed value.'
    }
    $profileEditor.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
    $report.profilePreview = 'passed'

    $startupLog = Join-Path $logPath 'startup.log'
    if (-not (Test-Path $startupLog)) { throw 'The app did not create its startup log.' }
    $startup = Get-Content $startupLog -Raw
    if ($startup -notmatch 'SAFE MODE ENABLED' -or $startup -notmatch 'Startup complete') {
        throw 'Startup log did not confirm safe mode and completed startup.'
    }
    $crashLog = Join-Path $logPath 'crash.log'
    if ((Test-Path $crashLog) -and (Get-Item $crashLog).LastWriteTime -ge $startedAt) {
        throw 'The app recorded a crash during GUI validation; see app-logs.'
    }
    if (!$app.CloseMainWindow() -or !$app.WaitForExit(10000)) { throw 'Could not close the safe-mode window.' }
    if ($env:GITHUB_ACTIONS -eq 'true') {
        # A disposable fixture mimics a game without applying any optimizations.
        $probeId = [guid]::NewGuid().ToString('N')
        $probeTitle = "Tray Probe $probeId"
        $probeExe = Join-Path $env:WINDIR 'System32/PING.EXE'
        if (Test-Path $profilesPath) { $originalProfiles = [IO.File]::ReadAllBytes($profilesPath) }
        $probeProfileWritten = $true
        ConvertTo-Json -InputObject @(@{ Id = $probeId; Name = $probeTitle; ProcessName = 'ping'; ExecutablePath = $probeExe;
            AutoBoost = $false; AutoRestore = $false; IsEnabled = $true }) | Set-Content -LiteralPath $profilesPath -Encoding ASCII
    }
    $app = Start-Process -FilePath $exePath -ArgumentList '-tray' -WorkingDirectory (Split-Path $exePath) -PassThru
    $tray = [IntPtr]::Zero
    $deadline = (Get-Date).AddSeconds(20)
    do {
        Start-Sleep -Milliseconds 250
        if ($app.HasExited) { throw 'Veloce exited while starting in the tray.' }
        $tray = [VeloceTrayTest]::FindWindow([NullString]::Value, 'Veloce notification icon')
        if ($tray -ne [IntPtr]::Zero) {
            $icon = New-Object VeloceTrayTest+IconIdentifier
            $icon.Size = [Runtime.InteropServices.Marshal]::SizeOf($icon)
            $icon.Window = $tray
            $icon.Id = 1
            $rectangle = New-Object VeloceTrayTest+Rect
            if ([VeloceTrayTest]::Shell_NotifyIconGetRect([ref]$icon, [ref]$rectangle) -eq 0) { break }
        }
    } while ((Get-Date) -lt $deadline)
    $app.Refresh()
    if ($tray -eq [IntPtr]::Zero -or [VeloceTrayTest]::Shell_NotifyIconGetRect([ref]$icon, [ref]$rectangle) -ne 0 -or
        $app.MainWindowHandle -ne [IntPtr]::Zero) { throw 'The tray icon was not registered or Veloce opened a window early.' }
    $mainWindow = Open-TrayWindow $tray
    Save-DesktopScreenshot 'tray-opened.png'
    Hide-TrayWindow $tray $mainWindow
    $mainWindow = Open-TrayWindow $tray
    $report.trayHideAndReopen = 'passed'
    if (!$app.CloseMainWindow()) { throw 'Could not send the window close request.' }
    Assert-WindowUnloaded $mainWindow 'Window close'
    if ([VeloceTrayTest]::Shell_NotifyIconGetRect([ref]$icon, [ref]$rectangle) -ne 0) { throw 'Window close removed the tray icon.' }
    $report.closeHidesToTray = 'passed'

    if ($probeProfileWritten) {
        $probe = Start-Process -FilePath $probeExe -ArgumentList '-n', '6', '127.0.0.1' -WindowStyle Hidden -PassThru
        $deadline = (Get-Date).AddSeconds(20)
        $snapshotDir = Join-Path $env:LOCALAPPDATA 'Veloce/Snapshots'
        do {
            Start-Sleep -Milliseconds 250
            if (Test-Path -LiteralPath $snapshotDir) {
                foreach ($file in (Get-ChildItem -LiteralPath $snapshotDir -Filter '*.json' -File)) {
                    $snapshot = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
                    if ($snapshot.GameSession.ProfileId -eq $probeId -and $snapshot.GameSession.EndedAt) {
                        if ($snapshot.IsActive -or $snapshot.Items.Count -ne 0) { throw 'The background probe unexpectedly applied optimizations.' }
                        $probeSnapshot = $file.FullName
                        break
                    }
                }
            }
        } while (!$probeSnapshot -and !$app.HasExited -and (Get-Date) -lt $deadline)
        if (!$probeSnapshot) { throw 'No completed game session was recorded while Veloce was in the tray.' }
        Assert-WindowUnloaded $mainWindow 'Background game monitoring'
        $report.backgroundGameSession = 'passed'
    }

    $mainWindow = Open-TrayWindow $tray
    if (![VeloceTrayTest]::PostMessage($mainWindow, 0x0112, [IntPtr]0xF020, [IntPtr]::Zero)) {
        throw 'Could not send the window minimize request.'
    }
    Assert-WindowUnloaded $mainWindow 'Window minimize'
    $mainWindow = Open-TrayWindow $tray
    $report.minimizeHidesToTray = 'passed'
    Hide-TrayWindow $tray $mainWindow $true
    $report.trayActivation = 'passed'
    $report.status = 'passed'
} catch {
    $report.error = $_.Exception.Message
    # Preserve the visible failure (including any startup error dialog).
    try { Save-DesktopScreenshot } catch { Write-Warning "Failure screenshot unavailable: $_" }
    throw
} finally {
    if ($null -ne $app) {
        $app.Refresh()
        if (-not $app.HasExited) { Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue }
    }
    if ($probe -and !$probe.HasExited) { Stop-Process -Id $probe.Id -Force -ErrorAction SilentlyContinue }
    if ($probeSnapshot) { Remove-Item -LiteralPath $probeSnapshot -Force }
    if ($probeProfileWritten) {
        if ($null -eq $originalProfiles) { Remove-Item -LiteralPath $profilesPath -Force -ErrorAction SilentlyContinue }
        else { [IO.File]::WriteAllBytes($profilesPath, $originalProfiles) }
    }
    if (Test-Path $logPath) { Copy-Item $logPath (Join-Path $outputPath 'app-logs') -Recurse -Force }
    $report.finishedAt = (Get-Date).ToString('o')
    $report | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $outputPath 'result.json') -Encoding UTF8
}
