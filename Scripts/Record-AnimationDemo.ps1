param(
    [string]$Executable = 'Source/Veloce.App/bin/Release/net10.0-windows/Veloce.exe',
    [string]$OutputDirectory = 'DemoOutput',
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

public static class VeloceDemoNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    public static extern bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    public static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);
}
'@

$exePath = (Resolve-Path $Executable).Path
$outputPath = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $outputPath | Out-Null

$configDir = Join-Path $env:LOCALAPPDATA 'Veloce'
$configPath = Join-Path $configDir 'config.json'
$originalConfigBytes = $null
$configBackedUp = $false
$app = $null
$ffmpegProc = $null
$steps = New-Object System.Collections.Generic.List[string]
$startedAt = Get-Date
$videoPath = Join-Path $outputPath 'veloce-animation-demo.mp4'
$report = [ordered]@{
    status = 'failed'
    startedAt = $startedAt.ToString('o')
    videoFile = $videoPath
    recorder = 'none'
    steps = @()
}

# ASCII-safe Unicode escapes so Windows PowerShell 5.1 never mangles Korean literals.
$lblAutoCapture = [regex]::Unescape('\uac8c\uc784 \uc2dc\uc791 \uc2dc \uc790\ub3d9 \uce21\uc815')
$lblSaveSettings = [regex]::Unescape('\uc124\uc815 \uc800\uc7a5')
$lblKoreanDefault = [regex]::Unescape('\ud55c\uad6d\uc5b4 (\uae30\ubcf8)')

function Add-Step([string]$msg) {
    $elapsed = [int]((Get-Date) - $startedAt).TotalMilliseconds
    $entry = "[${elapsed}ms] $msg"
    Write-Host $entry
    $steps.Add($entry)
}

function Save-Shot([string]$name, [int]$x = 0, [int]$y = 0, [int]$w = 0, [int]$h = 0) {
    $screen = [Windows.Forms.SystemInformation]::VirtualScreen
    if ($w -le 0 -or $h -le 0) {
        $x = $screen.X; $y = $screen.Y; $w = $screen.Width; $h = $screen.Height
    }
    $bitmap = [Drawing.Bitmap]::new($w, $h)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($x, $y, 0, 0, [Drawing.Size]::new($w, $h))
        $bitmap.Save((Join-Path $outputPath $name), [Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

function Find-ById([Windows.Automation.AutomationElement]$root, [string]$id) {
    $cond = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $cond)
}

function Find-ByNameAndType([Windows.Automation.AutomationElement]$root, [string]$name, [Windows.Automation.ControlType]$type) {
    $c1 = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $name)
    $c2 = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
    $root.FindFirst([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.AndCondition]::new($c1, $c2))
}

function Find-AllByType([Windows.Automation.AutomationElement]$root, [Windows.Automation.ControlType]$type) {
    $cond = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
    $root.FindAll([Windows.Automation.TreeScope]::Descendants, $cond)
}

function Move-CursorSmooth([int]$targetX, [int]$targetY, [int]$durationMs = 120) {
    $cur = [Windows.Forms.Cursor]::Position
    $stepsCount = [Math]::Max(4, [int]($durationMs / 15))
    for ($i = 1; $i -le $stepsCount; $i++) {
        $t = $i / [double]$stepsCount
        $ease = 1 - [Math]::Pow(1 - $t, 3)
        $nx = [int]($cur.X + ($targetX - $cur.X) * $ease)
        $ny = [int]($cur.Y + ($targetY - $cur.Y) * $ease)
        $null = [VeloceDemoNative]::SetCursorPos($nx, $ny)
        Start-Sleep -Milliseconds 12
    }
}

function Invoke-ScrollIntoView([Windows.Automation.AutomationElement]$el) {
    try {
        $scroll = $el.GetCurrentPattern([Windows.Automation.ScrollItemPattern]::Pattern)
        if ($scroll) {
            $scroll.ScrollIntoView()
            Start-Sleep -Milliseconds 150
        }
    } catch { }
}

function Click-Element([Windows.Automation.AutomationElement]$el, [int]$waitAfterMs = 500, [switch]$FallbackInvoke) {
    if ($null -eq $el) { throw 'Target element is null.' }
    Invoke-ScrollIntoView $el
    $rect = $el.Current.BoundingRectangle
    if ($rect.Width -gt 0 -and $rect.Height -gt 0 -and -not $el.Current.IsOffscreen) {
        $cx = [int]($rect.X + $rect.Width / 2)
        $cy = [int]($rect.Y + $rect.Height / 2)
        Move-CursorSmooth $cx $cy 120
        [VeloceDemoNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 40
        [VeloceDemoNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
    } elseif ($FallbackInvoke) {
        try {
            $el.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        } catch {
            $el.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
        }
    } else {
        throw "Element '$($el.Current.Name)' ($($el.Current.AutomationId)) is offscreen or empty."
    }
    if ($waitAfterMs -gt 0) { Start-Sleep -Milliseconds $waitAfterMs }
}

function Select-ComboItem([Windows.Automation.AutomationElement]$combo, [int]$index, [int]$waitAfterMs = 700) {
    if ($null -eq $combo) { throw 'ComboBox is null.' }
    Invoke-ScrollIntoView $combo
    $ec = $combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $rect = $combo.Current.BoundingRectangle
    if ($rect.Width -gt 0 -and $rect.Height -gt 0) {
        Move-CursorSmooth ([int]($rect.X + $rect.Width / 2)) ([int]($rect.Y + $rect.Height / 2)) 120
    }
    $ec.Expand()
    Start-Sleep -Milliseconds 450

    $itemCond = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)
    $items = $combo.FindAll([Windows.Automation.TreeScope]::Descendants, $itemCond)
    if ($items.Count -le $index) {
        $items = [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Descendants, $itemCond)
    }
    if ($items.Count -le $index) {
        $ec.Collapse()
        throw "ComboBox did not expose item at index $index (found $($items.Count))."
    }
    $item = $items[$index]
    $itemRect = $item.Current.BoundingRectangle
    if ($itemRect.Width -gt 0 -and $itemRect.Height -gt 0) {
        Move-CursorSmooth ([int]($itemRect.X + $itemRect.Width / 2)) ([int]($itemRect.Y + $itemRect.Height / 2)) 100
        Start-Sleep -Milliseconds 120
    }
    try {
        $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    } catch {
        Click-Element $item 100
    }
    try { $ec.Collapse() } catch { }
    if ($waitAfterMs -gt 0) { Start-Sleep -Milliseconds $waitAfterMs }
}

function Select-ComboByText([Windows.Automation.AutomationElement]$combo, [string]$text, [int]$waitAfterMs = 900) {
    if ($null -eq $combo) { throw 'ComboBox is null.' }
    Invoke-ScrollIntoView $combo
    $ec = $combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $rect = $combo.Current.BoundingRectangle
    if ($rect.Width -gt 0 -and $rect.Height -gt 0) {
        Move-CursorSmooth ([int]($rect.X + $rect.Width / 2)) ([int]($rect.Y + $rect.Height / 2)) 120
    }
    $ec.Expand()
    Start-Sleep -Milliseconds 420

    $item = Find-ByNameAndType $combo $text ([Windows.Automation.ControlType]::ListItem)
    if ($null -eq $item) {
        $item = Find-ByNameAndType ([Windows.Automation.AutomationElement]::RootElement) $text ([Windows.Automation.ControlType]::ListItem)
    }
    if ($null -eq $item) {
        $ec.Collapse()
        throw "ComboBox item '$text' not found."
    }
    $itemRect = $item.Current.BoundingRectangle
    if ($itemRect.Width -gt 0 -and $itemRect.Height -gt 0) {
        Move-CursorSmooth ([int]($itemRect.X + $itemRect.Width / 2)) ([int]($itemRect.Y + $itemRect.Height / 2)) 100
        Start-Sleep -Milliseconds 120
    }
    try {
        $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    } catch {
        Click-Element $item 100
    }
    try { $ec.Collapse() } catch { }
    if ($waitAfterMs -gt 0) { Start-Sleep -Milliseconds $waitAfterMs }
}

function Start-FfmpegCapture([int]$x, [int]$y, [int]$w, [int]$h) {
    $ffmpegCmd = Get-Command ffmpeg -ErrorAction SilentlyContinue
    if (-not $ffmpegCmd) {
        throw 'ffmpeg is not available on PATH.'
    }
    $psi = [Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $ffmpegCmd.Source
    $psi.Arguments = "-y -f gdigrab -framerate 30 -draw_mouse 1 -offset_x $x -offset_y $y -video_size ${w}x${h} -i desktop -c:v libx264 -preset fast -crf 18 -pix_fmt yuv420p -movflags +faststart `"$videoPath`""
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardError = $true
    $psi.RedirectStandardOutput = $true
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $proc = [Diagnostics.Process]::new()
    $proc.StartInfo = $psi
    $null = $proc.Start()
    $proc.BeginOutputReadLine()
    $stderrLog = Join-Path $outputPath 'ffmpeg.log'
    $script:ffmpegErrWriter = [IO.StreamWriter]::new($stderrLog, $false)
    Register-ObjectEvent -InputObject $proc -EventName ErrorDataReceived -Action {
        if ($EventArgs.Data -and $Event.MessageData) {
            try { $Event.MessageData.WriteLine($EventArgs.Data) } catch { }
        }
    } -MessageData $script:ffmpegErrWriter | Out-Null
    $proc.BeginErrorReadLine()
    return $proc
}

function Stop-FfmpegCapture {
    if ($null -eq $ffmpegProc) { return }
    try {
        if (-not $ffmpegProc.HasExited) {
            $ffmpegProc.StandardInput.WriteLine('q')
            $ffmpegProc.StandardInput.Flush()
            if (-not $ffmpegProc.WaitForExit(15000)) {
                Write-Warning 'ffmpeg did not exit gracefully; forcing stop.'
                $ffmpegProc.Kill()
                $null = $ffmpegProc.WaitForExit(5000)
            }
        }
    } finally {
        Start-Sleep -Milliseconds 300
        if ($script:ffmpegErrWriter) {
            try { $script:ffmpegErrWriter.Flush(); $script:ffmpegErrWriter.Dispose() } catch { }
            $script:ffmpegErrWriter = $null
        }
        Get-EventSubscriber | Where-Object { $_.SourceObject -eq $ffmpegProc } | Unregister-Event -ErrorAction SilentlyContinue
    }
}

try {
    if (-not [Environment]::UserInteractive) { throw 'An interactive Windows desktop is required.' }

    # Ensure OS client area animations are enabled during the demo recording.
    $null = [VeloceDemoNative]::SystemParametersInfo(0x1043, 0, [IntPtr]1, 0)

    New-Item -ItemType Directory -Force -Path $configDir | Out-Null
    if (Test-Path -LiteralPath $configPath) {
        $originalConfigBytes = [IO.File]::ReadAllBytes($configPath)
    }
    $configBackedUp = $true
    $demoConfig = [ordered]@{
        Theme = 'Dark'
        Language = 'ko-KR'
        UiAnimationMode = 'On'
        MonitoringMode = 0
        EnableAutoRestore = $true
        EnableNotifications = $true
        StartMinimizedToTray = $false
        EnableAutoPerformanceCapture = $false
    }
    $demoConfig | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $configPath -Encoding UTF8
    Add-Step 'Prepared clean demo config (Dark, ko-KR, UiAnimationMode=On)'

    $app = Start-Process -FilePath $exePath -ArgumentList '--safe-mode' -WorkingDirectory (Split-Path $exePath) -PassThru
    $deadline = (Get-Date).AddSeconds($StartupTimeoutSeconds)
    $window = $null
    while ((Get-Date) -lt $deadline) {
        $app.Refresh()
        if ($app.HasExited) { throw "Veloce exited before showing its window (code $($app.ExitCode))." }
        if ($app.MainWindowHandle -ne [IntPtr]::Zero) {
            $candidate = [Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
            if ($candidate.Current.Name -eq 'Veloce - Gaming System Utility' -and -not $candidate.Current.IsOffscreen) {
                $window = $candidate
                break
            }
        }
        Start-Sleep -Milliseconds 350
    }
    if ($null -eq $window) { throw 'Main window did not appear before timeout.' }

    $hwnd = $app.MainWindowHandle
    $screen = [Windows.Forms.SystemInformation]::WorkingArea
    $winW = [Math]::Min(1024, $screen.Width)
    $winH = [Math]::Min(680, $screen.Height)
    # Keep even width/height for yuv420p H.264 compatibility.
    if ($winW % 2 -ne 0) { $winW-- }
    if ($winH % 2 -ne 0) { $winH-- }
    $winX = $screen.X + [Math]::Max(0, [int](($screen.Width - $winW) / 2))
    $winY = $screen.Y + [Math]::Max(0, [int](($screen.Height - $winH) / 2))

    $null = [VeloceDemoNative]::MoveWindow($hwnd, $winX, $winY, $winW, $winH, $true)
    $null = [VeloceDemoNative]::SetForegroundWindow($hwnd)
    $window.SetFocus()
    Start-Sleep -Seconds 3

    $rect = New-Object VeloceDemoNative+Rect
    $null = [VeloceDemoNative]::GetWindowRect($hwnd, [ref]$rect)
    $capX = [Math]::Max($screen.X, $rect.Left)
    $capY = [Math]::Max($screen.Y, $rect.Top)
    $capW = [Math]::Min($screen.Right - $capX, $rect.Right - $capX)
    $capH = [Math]::Min($screen.Bottom - $capY, $rect.Bottom - $capY)
    if ($capW % 2 -ne 0) { $capW-- }
    if ($capH % 2 -ne 0) { $capH-- }
    $report.captureBounds = @{ x = $capX; y = $capY; width = $capW; height = $capH }
    $report.screenWorkingArea = @{ x = $screen.X; y = $screen.Y; width = $screen.Width; height = $screen.Height }

    $ffmpegProc = Start-FfmpegCapture $capX $capY $capW $capH
    $report.recorder = 'ffmpeg-gdigrab-30fps'
    Start-Sleep -Milliseconds 600
    Add-Step "Started ffmpeg recording (${capW}x${capH} at ${capX},${capY})"

    # 1. Sidebar collapse / expand animation
    $toggleBtn = Find-ById $window 'Navigation.SidebarToggle'
    Click-Element $toggleBtn 750
    Add-Step 'Sidebar overlay expanded (60 -> 232px)'
    Click-Element $toggleBtn 750
    Add-Step 'Sidebar overlay collapsed (232 -> 60px)'

    # 2. Performance page + auto-capture accordion + Expander chevron/accordion
    $perfNav = Find-ById $window 'Navigation.Performance'
    Click-Element $perfNav 750
    Add-Step 'Opened Performance page'

    $autoCap = Find-ByNameAndType $window $lblAutoCapture ([Windows.Automation.ControlType]::CheckBox)
    if ($null -ne $autoCap) {
        Click-Element $autoCap 700 -FallbackInvoke
        Add-Step 'Toggled Auto-Capture ON (delay presets accordion open)'
        Click-Element $autoCap 550 -FallbackInvoke
        Add-Step 'Toggled Auto-Capture OFF (delay presets accordion close)'
    } else {
        Add-Step 'Warning: Auto-Capture checkbox not found by Korean name'
    }

    $bench = Find-ById $window 'Performance.BoostBenchmark'
    if ($null -ne $bench) {
        Invoke-ScrollIntoView $bench
        $benchPattern = $bench.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
        $benchPattern.Expand()
        Start-Sleep -Milliseconds 750
        Add-Step 'Expanded Boost Benchmark expander'
        $benchPattern.Collapse()
        Start-Sleep -Milliseconds 550
        Add-Step 'Collapsed Boost Benchmark expander'
    }

    # 3. Settings page: schedule accordion, unsaved banner, saved badge pop, theme crossfade, language switch, animation off/on contrast
    $settingsNav = Find-ById $window 'Navigation.Settings'
    Click-Element $settingsNav 750
    Add-Step 'Opened Settings page'

    $monMode = Find-ById $window 'Monitoring.Mode'
    Select-ComboItem $monMode 1 900
    Add-Step 'Selected Scheduled monitoring mode (schedule & unsaved banner accordions)'

    $saveBtn = Find-ByNameAndType $window $lblSaveSettings ([Windows.Automation.ControlType]::Button)
    Click-Element $saveBtn 1000 -FallbackInvoke
    Add-Step 'Saved settings (unsaved banner closed, saved badge popped)'

    Select-ComboItem $monMode 0 650
    $saveBtn = Find-ByNameAndType $window $lblSaveSettings ([Windows.Automation.ControlType]::Button)
    Click-Element $saveBtn 650 -FallbackInvoke
    Add-Step 'Restored Always monitoring mode'

    # Find Theme ComboBox (first ComboBox in SettingsView that is not Monitoring.Mode)
    $themeCombo = $null
    foreach ($cb in (Find-AllByType $window ([Windows.Automation.ControlType]::ComboBox))) {
        if ($cb.Current.AutomationId -ne 'Monitoring.Mode') {
            $themeCombo = $cb
            break
        }
    }
    if ($null -ne $themeCombo) {
        Select-ComboByText $themeCombo 'Light' 1000
        Add-Step 'Switched theme Dark -> Light (crossfade)'
    } else {
        throw 'Theme ComboBox not found in SettingsView.'
    }

    $enBtn = Find-ByNameAndType $window 'English' ([Windows.Automation.ControlType]::Button)
    Click-Element $enBtn 850 -FallbackInvoke
    Add-Step 'Switched language ko-KR -> en-US (refresh fade)'
    Save-Shot 'light-en-settings.png' $capX $capY $capW $capH

    $koBtn = Find-ByNameAndType $window 'Korean' ([Windows.Automation.ControlType]::Button)
    if ($null -eq $koBtn) { $koBtn = Find-ByNameAndType $window $lblKoreanDefault ([Windows.Automation.ControlType]::Button) }
    Click-Element $koBtn 750 -FallbackInvoke
    Add-Step 'Switched language en-US -> ko-KR'

    Select-ComboByText $themeCombo 'Dark' 950
    Add-Step 'Switched theme Light -> Dark (crossfade)'

    $animOff = Find-ById $window 'Settings.UiAnimation.Off'
    Click-Element $animOff 500 -FallbackInvoke
    Add-Step 'Set UI Animation mode -> Off'
    Click-Element $toggleBtn 450
    Click-Element $toggleBtn 450
    Add-Step 'Toggled sidebar instantly with animations Off (0ms contrast)'

    $animOn = Find-ById $window 'Settings.UiAnimation.On'
    Click-Element $animOn 500 -FallbackInvoke
    Add-Step 'Set UI Animation mode -> On'

    # 4. Command palette (Ctrl+K) + minimum window size (760x500)
    $paletteBtn = Find-ById $window 'Navigation.CommandPalette'
    Click-Element $paletteBtn 700 -FallbackInvoke
    Add-Step 'Opened Command Palette'
    [Windows.Forms.SendKeys]::SendWait('{ESC}')
    Start-Sleep -Milliseconds 550
    Add-Step 'Closed Command Palette with Esc'

    $dashNav = Find-ByNameAndType $window ([regex]::Unescape('\ub300\uc2dc\ubcf4\ub4dc')) ([Windows.Automation.ControlType]::RadioButton)
    if ($null -ne $dashNav) {
        Click-Element $dashNav 700 -FallbackInvoke
        Add-Step 'Returned to Dashboard'
    }

    # Resize to minimum supported window size 760x500 (keep recording inside original capture region)
    $minW = 760; $minH = 500
    $minX = $capX + [int](($capW - $minW) / 2)
    $minY = $capY + [int](($capH - $minH) / 2)
    $null = [VeloceDemoNative]::MoveWindow($hwnd, $minX, $minY, $minW, $minH, $true)
    Start-Sleep -Milliseconds 700
    Add-Step 'Resized window to minimum size 760x500'
    Save-Shot 'minsize-760x500-dashboard.png' $minX $minY $minW $minH

    Click-Element $settingsNav 700 -FallbackInvoke
    Save-Shot 'minsize-760x500-settings.png' $minX $minY $minW $minH
    Add-Step 'Captured Settings at minimum size 760x500'

    Click-Element $toggleBtn 550
    Click-Element $toggleBtn 550
    Add-Step 'Toggled sidebar at minimum size 760x500'

    Start-Sleep -Milliseconds 400
    $report.status = 'passed'
} catch {
    $report.error = $_.Exception.Message
    Write-Error $_.Exception.Message
    try { Save-Shot 'demo-failure.png' } catch { }
    throw
} finally {
    Stop-FfmpegCapture
    if ($null -ne $app) {
        $app.Refresh()
        if (-not $app.HasExited) {
            $null = $app.CloseMainWindow()
            if (-not $app.WaitForExit(5000)) {
                Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
            }
        }
    }
    if ($configBackedUp) {
        if ($null -eq $originalConfigBytes) {
            Remove-Item -LiteralPath $configPath -Force -ErrorAction SilentlyContinue
        } else {
            [IO.File]::WriteAllBytes($configPath, $originalConfigBytes)
        }
    }
    if (Test-Path -LiteralPath $videoPath) {
        $report.videoBytes = (Get-Item -LiteralPath $videoPath).Length
    }
    $report.steps = @($steps)
    $report.finishedAt = (Get-Date).ToString('o')
    $report | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $outputPath 'demo-result.json') -Encoding UTF8
}
