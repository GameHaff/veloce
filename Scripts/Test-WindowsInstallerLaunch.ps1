param([string]$Setup = 'Build/Installer/Veloce-Setup-win-x64.exe')
$ErrorActionPreference = 'Stop'
if (!$env:CI -or ![Environment]::UserInteractive) { throw 'A disposable interactive CI desktop is required.' }
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class VeloceTokenCheck {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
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
    $startedFromSetup = $false
    $reportedWindows = @{}
    while ((Get-Date) -lt $deadline -and !$startedFromSetup) {
        Start-Sleep -Seconds 2
        $app = Get-Process -Name Veloce -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $destination 'Veloce.exe') } | Select-Object -First 1
        if ($app) { $startedFromSetup = $true; break }
        $root = [Windows.Automation.AutomationElement]::RootElement
        $windows = $root.FindAll([Windows.Automation.TreeScope]::Children, [Windows.Automation.Condition]::TrueCondition)
        foreach ($window in $windows) {
            $windowKey = $window.Current.ClassName + ' / ' + $window.Current.Name
            if ($window.Current.Name -and !$reportedWindows.ContainsKey($windowKey)) {
                Write-Host "Visible window: $windowKey"
                $reportedWindows[$windowKey] = $true
            }
            if ($window.Current.Name -notmatch 'Veloce') { continue }
            if ($window.Current.ClassName -notlike '*WizardForm*') { continue }
            if (![VeloceTokenCheck]::SetForegroundWindow([IntPtr]$window.Current.NativeWindowHandle)) {
                throw 'Could not activate the installer wizard.'
            }
            [Windows.Forms.SendKeys]::SendWait('{ENTER}')
        }
    }
    if (!$startedFromSetup) { throw 'Veloce did not start from the installer finish page.' }
    if (![VeloceTokenCheck]::IsElevated($app.Handle)) { throw 'The app started without an elevated token.' }
    Write-Host 'The installer finish page launched Veloce with an elevated token.'
} finally {
    if ($app -and !$app.HasExited) { Stop-Process -Id $app.Id -Force }
    if ($installer -and !$installer.HasExited) { Stop-Process -Id $installer.Id -Force -ErrorAction SilentlyContinue }
    $uninstaller = Join-Path $destination 'unins000.exe'
    if (Test-Path $uninstaller) { Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait }
    if (Test-Path $destination) { Remove-Item -LiteralPath $destination -Recurse -Force -ErrorAction SilentlyContinue }
}
