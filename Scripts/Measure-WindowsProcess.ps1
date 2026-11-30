param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Candidate,
    [string]$Previous,
    [string]$OutputDirectory = 'WindowsPerformance',
    [int]$WarmupSeconds = 10,
    [int]$SampleSeconds = 20,
    [int]$TraySampleSeconds = 120
)

$ErrorActionPreference = 'Stop'
$outputPath = New-Item -ItemType Directory -Force $OutputDirectory
$machine = Get-CimInstance Win32_OperatingSystem
$processors = [Environment]::ProcessorCount

function Measure-App([string]$path, [bool]$tray, [int]$seconds) {
    $exe = (Resolve-Path $path).Path
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $app = if ($tray) { Start-Process $exe -ArgumentList '-tray' -WorkingDirectory (Split-Path $exe) -PassThru }
        else { Start-Process $exe -WorkingDirectory (Split-Path $exe) -PassThru }
    try {
        $startupMs = $null
        if (!$tray) {
            do {
                $app.Refresh()
                if ($app.HasExited -or $watch.Elapsed.TotalSeconds -gt 60) {
                    throw "The app failed to show a window: $exe"
                }
                Start-Sleep -Milliseconds 50
            } until ($app.MainWindowHandle -ne [IntPtr]::Zero -and $app.Responding)
            $startupMs = [math]::Round($watch.Elapsed.TotalMilliseconds, 1)
        }
        Start-Sleep -Seconds $WarmupSeconds
        $app.Refresh()
        if ($app.HasExited -or ($tray -and $app.MainWindowHandle -ne [IntPtr]::Zero)) {
            throw "The app did not remain running in the expected window mode: $exe"
        }
        $startCpu = $app.TotalProcessorTime.TotalSeconds
        $watch.Restart()
        $samples = @(
            for ($i = 0; $i -lt $seconds; $i++) {
                Start-Sleep -Seconds 1
                $app.Refresh()
                if ($app.HasExited) { throw "The app exited during sampling: $exe" }
                [pscustomobject]@{
                    WorkingSetMiB = $app.WorkingSet64 / 1MB
                    PrivateMiB = $app.PrivateMemorySize64 / 1MB
                    Threads = $app.Threads.Count
                    Handles = $app.HandleCount
                }
            }
        )
        $cpuDelta = $app.TotalProcessorTime.TotalSeconds - $startCpu
        return [ordered]@{
            StartupMs = $startupMs
            DurationSeconds = [math]::Round($watch.Elapsed.TotalSeconds, 2)
            CpuPercent = [math]::Round(100 * $cpuDelta / $watch.Elapsed.TotalSeconds / $processors, 4)
            WorkingSetMiB = [math]::Round(($samples.WorkingSetMiB | Measure-Object -Average).Average, 1)
            PrivateMiB = [math]::Round(($samples.PrivateMiB | Measure-Object -Average).Average, 1)
            Threads = [math]::Round(($samples.Threads | Measure-Object -Average).Average, 1)
            Handles = [math]::Round(($samples.Handles | Measure-Object -Average).Average, 1)
            PrivateGrowthMiB = [math]::Round($samples[-1].PrivateMiB - $samples[0].PrivateMiB, 1)
            HandleGrowth = $samples[-1].Handles - $samples[0].Handles
        }
    }
    finally {
        if (!$app.HasExited) { Stop-Process -Id $app.Id -Force }
        $app.WaitForExit()
        $app.Dispose()
    }
}

[ordered]@{
    OS = $machine.Caption
    Build = $machine.BuildNumber
    LogicalProcessors = $processors
    Scenario = 'Open idle main window or tray at default settings, no game, one run per case'
    WarmupSeconds = $WarmupSeconds
    Baseline = Measure-App $Baseline $false $SampleSeconds
    Previous = if ($Previous) { Measure-App $Previous $false $SampleSeconds }
    Candidate = Measure-App $Candidate $false $SampleSeconds
    PreviousTray = if ($Previous) { Measure-App $Previous $true $TraySampleSeconds }
    CandidateTray = Measure-App $Candidate $true $TraySampleSeconds
} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $outputPath.FullName 'idle-comparison.json') -Encoding utf8
