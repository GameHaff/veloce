using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Veloce.Core.Logging;

namespace Veloce.Management
{
    /// <summary>
    /// Registers Veloce to start at user sign-in. Veloce runs elevated (it changes power plans, services and
    /// HKLM settings), and Windows silently blocks elevated programs started from the Run key, so a
    /// Task Scheduler logon task with highest privileges is used. The Run key is only a fallback.
    /// </summary>
    public static class AutoStartManager
    {
        public const string TaskName = "Veloce AutoStart";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "Veloce";

        public static bool IsEnabled()
        {
            return TaskExists() || RunKeyValue() != null;
        }

        /// <summary>Enables or disables auto start. Returns false if the change could not be applied.</summary>
        public static bool Apply(bool enable, string executablePath)
        {
            try
            {
                if (!enable)
                {
                    DeleteTask();
                    RemoveRunKey();
                    Logger.Info("Auto start disabled", "AutoStart");
                    return !IsEnabled();
                }

                string command = $"\"{executablePath}\" --minimized";

                // Recreate the task so a moved executable path is always picked up. The XML form is required
                // to lift the defaults that would otherwise break a resident app: no start on battery power
                // and a 72 hour execution time limit.
                DeleteTask();
                string xmlPath = Path.Combine(Path.GetTempPath(), $"veloce-task-{Guid.NewGuid():N}.xml");
                int code;
                string output;
                try
                {
                    File.WriteAllText(xmlPath, BuildTaskXml(executablePath), Encoding.Unicode);
                    (code, output) = RunSchtasks("/Create", "/F", "/TN", TaskName, "/XML", xmlPath);
                }
                finally
                {
                    try { File.Delete(xmlPath); } catch { }
                }

                if (code == 0)
                {
                    RemoveRunKey();
                    Logger.Info("Auto start enabled via Task Scheduler", "AutoStart");
                    return true;
                }

                Logger.Warning($"schtasks failed ({code}): {output.Trim()}. Falling back to Run key.", "AutoStart");
                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
                key.SetValue(RunValueName, command);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to update auto start: {ex.Message}", "AutoStart");
                return false;
            }
        }

        private static string BuildTaskXml(string executablePath)
        {
            string user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name) ?? string.Empty;
            string exe = SecurityElement.Escape(executablePath) ?? string.Empty;
            string workDir = SecurityElement.Escape(Path.GetDirectoryName(executablePath) ?? string.Empty) ?? string.Empty;

            return $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>Starts Veloce in the system tray at sign-in.</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{user}</UserId>
      <Delay>PT15S</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{user}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{exe}</Command>
      <Arguments>--minimized</Arguments>
      <WorkingDirectory>{workDir}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>";
        }

        private static bool TaskExists()
        {
            try
            {
                return RunSchtasks("/Query", "/TN", TaskName).ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        private static void DeleteTask()
        {
            try
            {
                if (TaskExists()) RunSchtasks("/Delete", "/F", "/TN", TaskName);
            }
            catch { }
        }

        private static string? RunKeyValue()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
                return key?.GetValue(RunValueName) as string;
            }
            catch
            {
                return null;
            }
        }

        private static void RemoveRunKey()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
                key?.DeleteValue(RunValueName, false);
            }
            catch { }
        }

        private static (int ExitCode, string Output) RunSchtasks(params string[] args)
        {
            var psi = new ProcessStartInfo("schtasks.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var p = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start schtasks.exe");
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000))
            {
                try { p.Kill(); } catch { }
                return (-1, "timeout");
            }
            return (p.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
        }
    }
}
