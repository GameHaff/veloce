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
    private delegate bool EnumCallback(IntPtr window, IntPtr context);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumCallback callback, IntPtr context);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int size);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    public static bool ClickNext(IntPtr parent) {
        bool clicked = false;
        EnumChildWindows(parent, (window, context) => {
            var label = new System.Text.StringBuilder(256);
            GetWindowText(window, label, label.Capacity);
            var text = label.ToString().Replace("&", "").Trim();
            if (!clicked && IsWindowVisible(window) && IsWindowEnabled(window) &&
                (text.StartsWith("Next", StringComparison.OrdinalIgnoreCase) || text.Equals("Install", StringComparison.OrdinalIgnoreCase) || text.Equals("Finish", StringComparison.OrdinalIgnoreCase))) {
                clicked = PostMessage(window, 0xF5, IntPtr.Zero, IntPtr.Zero);
            }
            return !clicked;
        }, IntPtr.Zero);
        return clicked;
    }
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool GetTokenInformation(IntPtr token, int kind, out int value, int size, out int returned);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    public static bool IsElevated(IntPtr process) {
        IntPtr token;
        if (!OpenProcessToken(process, 8, out token)) throw new System.ComponentModel.Win32Exception();
        try { int elevated, size; if (!GetTokenInformation(token, 20, out elevated, 4, out size)) throw new System.ComponentModel.Win32Exception(); return elevated != 0; }
        finally { CloseHandle(token); }
    }
    public static int GetElevationType(IntPtr process) {
        IntPtr token;
        if (!OpenProcessToken(process, 8, out token)) throw new System.ComponentModel.Win32Exception();
        try { int type, size; if (!GetTokenInformation(token, 18, out type, 4, out size)) throw new System.ComponentModel.Win32Exception(); return type; }
        finally { CloseHandle(token); }
    }
}
'@
$issContent = Get-Content -LiteralPath 'Installer/Veloce.iss' -Raw
if ($issContent -match 'runasoriginaluser' -or $issContent -notmatch 'runascurrentuser') {
    throw 'Installer/Veloce.iss must launch Veloce with runascurrentuser and not runasoriginaluser.'
}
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
            if ([VeloceTokenCheck]::ClickNext([IntPtr]$window.Current.NativeWindowHandle)) { Write-Host 'Advanced installer wizard.' }
        }
    }
    if (!$startedFromSetup) { throw 'Veloce did not start from the installer finish page.' }
    $appElevated = [VeloceTokenCheck]::IsElevated($app.Handle)
    $appElevationType = [VeloceTokenCheck]::GetElevationType($app.Handle)
    $selfElevationType = [VeloceTokenCheck]::GetElevationType([Diagnostics.Process]::GetCurrentProcess().Handle)
    Write-Host "Elevation check: appElevated=$appElevated, appType=$appElevationType, launchingContextType=$selfElevationType (1=Default, 2=Full, 3=Limited)"
    if (!$appElevated) { throw 'The app did not start with administrator privileges.' }
    $brokerRunning = Get-Process -Name Veloce.PowerBroker -ErrorAction SilentlyContinue
    if ($brokerRunning) { throw 'The elevated power broker started unexpectedly at launch.' }
    Write-Host 'The installer finish page launched Veloce elevated without starting the power broker.'
} finally {
    if ($app) {
        $app.Refresh()
        if (!$app.HasExited) { Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue; $null = $app.WaitForExit(5000) }
    }
    if ($installer) {
        $installer.Refresh()
        if (!$installer.HasExited) { Stop-Process -Id $installer.Id -Force -ErrorAction SilentlyContinue; $null = $installer.WaitForExit(5000) }
    }
    $uninstaller = Join-Path $destination 'unins000.exe'
    if (Test-Path -LiteralPath $uninstaller) { Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait }
    if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Recurse -Force -ErrorAction SilentlyContinue }
}
