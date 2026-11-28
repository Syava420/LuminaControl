using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace LuminaControl;

public static class StartupManager
{
    public const string TaskName = "LuminaControl";
    private const string LegacyRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string LegacyRunValueName = "LuminaControl";

    public static bool IsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex)
        {
            Logger.Log($"StartupManager: IsElevated failed: {ex.Message}");
            return false;
        }
    }

    public static bool IsStartupEnabled() => IsTaskRegistered() || HasLegacyRunEntry();

    public static (bool Ok, string? ErrorMessage) SetStartupEnabled(bool enable)
    {
        if (enable)
            return EnableElevatedTaskStartup();

        return DisableAllStartupEntries();
    }

    public static bool TryRunScheduledTaskNow()
    {
        var (exitCode, output) = RunSchtasks($"/Run /TN \"{TaskName}\"");
        if (exitCode != 0)
        {
            Logger.Log($"StartupManager: /Run failed (exit={exitCode}): {output}");
            return false;
        }
        return true;
    }

    private static (bool Ok, string? ErrorMessage) EnableElevatedTaskStartup()
    {
        string exePath = Environment.ProcessPath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LuminaControl.exe");
        string workingDir = Path.GetDirectoryName(exePath) ?? AppDomain.CurrentDomain.BaseDirectory;
        string userSid;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            userSid = identity.User?.Value ?? Environment.UserName;
        }
        catch (Exception ex)
        {
            Logger.Log($"StartupManager: cannot resolve current SID: {ex.Message}");
            return (false, "Не удалось определить текущего пользователя Windows.");
        }

        string xml = BuildTaskXml(userSid, exePath, workingDir);
        string tempXmlPath = Path.Combine(Path.GetTempPath(), $"luminacontrol_task_{Guid.NewGuid():N}.xml");

        try
        {
            File.WriteAllText(tempXmlPath, xml, Encoding.Unicode);
            var (exitCode, output) = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{tempXmlPath}\" /F");
            if (exitCode != 0)
            {
                Logger.Log($"StartupManager: /Create failed (exit={exitCode}): {output}");
                string msg = IsElevated()
                    ? "Не удалось создать задачу автозапуска в Планировщике Windows."
                    : "Чтобы включить автозапуск с правами администратора, один раз запустите LuminaControl от имени администратора.";
                return (false, msg);
            }

            RemoveLegacyRunEntry();
            Logger.Log($"StartupManager: elevated autostart task enabled for {exePath}");
            return (true, null);
        }
        catch (Exception ex)
        {
            Logger.Log($"StartupManager: EnableElevatedTaskStartup error: {ex.Message}");
            return (false, $"Ошибка настройки автозапуска: {ex.Message}");
        }
        finally
        {
            try
            {
                if (File.Exists(tempXmlPath))
                    File.Delete(tempXmlPath);
            }
            catch (IOException ex)
            {
                Logger.Log($"StartupManager: failed to delete temp XML: {ex.Message}");
            }
        }
    }

    private static (bool Ok, string? ErrorMessage) DisableAllStartupEntries()
    {
        bool hadTask = IsTaskRegistered();
        if (hadTask)
        {
            var (exitCode, output) = RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
            if (exitCode != 0)
            {
                Logger.Log($"StartupManager: /Delete failed (exit={exitCode}): {output}");
                string msg = IsElevated()
                    ? "Не удалось удалить задачу автозапуска в Планировщике Windows."
                    : "Чтобы отключить автозапуск с правами администратора, запустите LuminaControl от имени администратора.";
                return (false, msg);
            }
        }

        RemoveLegacyRunEntry();
        Logger.Log("StartupManager: autostart disabled");
        return (true, null);
    }

    private static bool IsTaskRegistered()
    {
        var (exitCode, _) = RunSchtasks($"/Query /TN \"{TaskName}\"");
        return exitCode == 0;
    }

    private static bool HasLegacyRunEntry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKeyPath, false);
            return key?.GetValue(LegacyRunValueName) != null;
        }
        catch (Exception ex)
        {
            Logger.Log($"StartupManager: reading legacy Run key failed: {ex.Message}");
            return false;
        }
    }

    private static void RemoveLegacyRunEntry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKeyPath, true);
            key?.DeleteValue(LegacyRunValueName, false);
        }
        catch (Exception ex)
        {
            Logger.Log($"StartupManager: deleting legacy Run key failed: {ex.Message}");
        }
    }

    private static string BuildTaskXml(string userSid, string exePath, string workingDir)
    {
        string sidEsc = SecurityElement.Escape(userSid) ?? userSid;
        string cmdEsc = SecurityElement.Escape(exePath) ?? exePath;
        string dirEsc = SecurityElement.Escape(workingDir) ?? workingDir;

        return $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.3" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>LuminaControl startup with elevated privileges for remote input control</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{sidEsc}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{sidEsc}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>false</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>{cmdEsc}</Command>
      <Arguments>--minimized</Arguments>
      <WorkingDirectory>{dirEsc}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
""";
    }

    private static (int ExitCode, string Output) RunSchtasks(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            if (proc == null)
                return (-1, "Failed to start schtasks.exe");

            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(8000);
            string combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}";
            return (proc.ExitCode, combined.Trim());
        }
        catch (Exception ex)
        {
            Logger.Log($"StartupManager: RunSchtasks error: {ex.Message}");
            return (-1, ex.Message);
        }
    }
}
