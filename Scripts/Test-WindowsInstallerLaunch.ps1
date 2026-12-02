param([string]$Setup = 'Build/Installer/Veloce-Setup-win-x64.exe')
$ErrorActionPreference = 'Stop'
if (!$env:CI -or ![Environment]::UserInteractive) { throw 'A disposable interactive CI desktop is required.' }
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class VeloceTokenCheck {
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool GetTokenInformation(IntPtr token, int kind, out int value, int size, out int returned);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    public static bool IsElevated(IntPtr process) {
        IntPtr token;
        if (!OpenProcessToken(process, 8, out token)) throw new System.ComponentModel.Win32Exception();
        try { int elevated, size; if (!GetTokenInformation(token, 20, out elevated, 4, out size)) throw new System.ComponentModel.Win32Exception(); return elevated != 0; }
        finally { CloseHandle(token); }
    }
}
'@
$setupPath = (Resolve-Path $Setup).Path
$destination = Join-Path $env:RUNNER_TEMP ('Veloce Launch ' + [guid]::NewGuid().ToString('N'))
$installer = $null
$app = $null
try {
    $installer = Start-Process -FilePath $setupPath -ArgumentList @('/LANG=english', '/NOICONS', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=`"$destination`"") -PassThru
    $deadline = (Get-Date).AddSeconds(120)
    $sawFinish = $false
    $reportedWindows = @{}
    while ((Get-Date) -lt $deadline -and !$sawFinish) {
        Start-Sleep -Milliseconds 500
        $root = [Windows.Automation.AutomationElement]::RootElement
        $windows = $root.FindAll([Windows.Automation.TreeScope]::Children, [Windows.Automation.Condition]::TrueCondition)
        foreach ($window in $windows) {
            $windowKey = $window.Current.ClassName + ' / ' + $window.Current.Name
            if ($window.Current.Name -and !$reportedWindows.ContainsKey($windowKey)) {
                Write-Host "Visible window: $windowKey"
                $reportedWindows[$windowKey] = $true
            }
            if ($window.Current.Name -notmatch 'Veloce') { continue }
            $buttons = $window.FindAll([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button))
            foreach ($button in $buttons) {
                if (!$button.Current.IsEnabled -or $button.Current.Name -notmatch '(?i)(next|install|finish)') { continue }
                if ($button.Current.Name -match '(?i)finish') {
                    $checkboxes = $window.FindAll([Windows.Automation.TreeScope]::Descendants,
                        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::CheckBox))
                    $launch = @($checkboxes | Where-Object { $_.Current.Name -match '(?i)launch.*veloce' })
                    if ($launch.Count -ne 1 -or $launch[0].GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne [Windows.Automation.ToggleState]::On) {
                        throw 'The launch-after-install checkbox was missing or not selected.'
                    }
                    $sawFinish = $true
                }
                $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                break
            }
        }
    }
    if (!$sawFinish) { throw 'Installer did not reach the launch-after-install page.' }
    $deadline = (Get-Date).AddSeconds(45)
    do {
        Start-Sleep -Milliseconds 500
        $app = Get-Process -Name Veloce -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $destination 'Veloce.exe') } | Select-Object -First 1
    } while (!$app -and (Get-Date) -lt $deadline)
    if (!$app) { throw 'Veloce did not start from the installer finish page.' }
    if (![VeloceTokenCheck]::IsElevated($app.Handle)) { throw 'The app started without an elevated token.' }
    Write-Host 'The installer finish page launched Veloce with an elevated token.'
} finally {
    if ($app -and !$app.HasExited) { Stop-Process -Id $app.Id -Force }
    if ($installer -and !$installer.HasExited) { Stop-Process -Id $installer.Id -Force -ErrorAction SilentlyContinue }
    $uninstaller = Join-Path $destination 'unins000.exe'
    if (Test-Path $uninstaller) { Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait }
    if (Test-Path $destination) { Remove-Item -LiteralPath $destination -Recurse -Force -ErrorAction SilentlyContinue }
}
