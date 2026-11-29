param(
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Candidate,
    [string]$OutputDirectory = 'WindowsPerformance',
    [int]$WarmupSeconds = 10,
    [int]$SampleSeconds = 20
)

$ErrorActionPreference = 'Stop'
$outputPath = New-Item -ItemType Directory -Force $OutputDirectory
$machine = Get-CimInstance Win32_OperatingSystem
$processors = [Environment]::ProcessorCount

function Measure-App([string]$path) {
    $exe = (Resolve-Path $path).Path
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $app = Start-Process $exe -WorkingDirectory (Split-Path $exe) -PassThru
    try {
        do {
            $app.Refresh()
            if ($app.HasExited -or $watch.Elapsed.TotalSeconds -gt 60) {
                throw "The app failed to show a window: $exe"
            }
            Start-Sleep -Milliseconds 50
        } until ($app.MainWindowHandle -ne [IntPtr]::Zero -and $app.Responding)
        $startupMs = $watch.Elapsed.TotalMilliseconds
        Start-Sleep -Seconds $WarmupSeconds
        $app.Refresh()
        $startCpu = $app.TotalProcessorTime.TotalSeconds
        $watch.Restart()
        $samples = @(
            for ($i = 0; $i -lt $SampleSeconds; $i++) {
                Start-Sleep -Seconds 1
                $app.Refresh()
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
            StartupMs = [math]::Round($startupMs, 1)
            DurationSeconds = [math]::Round($watch.Elapsed.TotalSeconds, 2)
            CpuPercent = [math]::Round(100 * $cpuDelta / $watch.Elapsed.TotalSeconds / $processors, 4)
            WorkingSetMiB = [math]::Round(($samples.WorkingSetMiB | Measure-Object -Average).Average, 1)
            PrivateMiB = [math]::Round(($samples.PrivateMiB | Measure-Object -Average).Average, 1)
            Threads = [math]::Round(($samples.Threads | Measure-Object -Average).Average, 1)
            Handles = [math]::Round(($samples.Handles | Measure-Object -Average).Average, 1)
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
    Scenario = 'Open idle main window at default settings, no game, one run each'
    WarmupSeconds = $WarmupSeconds
    Baseline = Measure-App $Baseline
    Candidate = Measure-App $Candidate
} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $outputPath.FullName 'idle-comparison.json') -Encoding utf8
