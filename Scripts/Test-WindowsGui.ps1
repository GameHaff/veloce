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

$exePath = (Resolve-Path $Executable).Path
$outputPath = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $outputPath | Out-Null
$logPath = Join-Path $env:LOCALAPPDATA 'Veloce/Logs'
$startedAt = Get-Date
$app = $null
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
    $baseline = Find-Element 'Performance.SaveBaseline'
    if ($null -eq $baseline -or $baseline.Current.IsOffscreen -or $baseline.Current.IsEnabled -or
        $baseline.Current.BoundingRectangle.Width -le 0) {
        throw 'The performance page did not expose the disabled baseline button before a capture.'
    }
    Save-DesktopScreenshot 'performance.png'
    $report.performanceNavigation = 'passed'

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
    if (Test-Path $logPath) { Copy-Item $logPath (Join-Path $outputPath 'app-logs') -Recurse -Force }
    $report.finishedAt = (Get-Date).ToString('o')
    $report | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $outputPath 'result.json') -Encoding UTF8
}
