using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace SftpNetDrive.Services;

/// <summary>
/// Registers / removes the app as a Windows logon startup entry via Task Scheduler.
/// Uses a task XML file so the exe path never needs command-line quoting — spaces in
/// "Program Files" paths cannot break the argument parsing.
/// </summary>
public static class StartupService
{
    internal const string RegisterStartupArg    = "--register-startup";
    internal const string UnregisterStartupArg  = "--unregister-startup";

    // Per-user task name (SID) so every account on the machine has its own task.
    private static string TaskName =>
        $"SftpNetDrive_{WindowsIdentity.GetCurrent().User!.Value}";

    public static bool Enable() =>
        Environment.ProcessPath is { } exe && CreateTaskViaXml(exe);

    public static void Disable() =>
        Schtasks($"/Delete /TN \"{TaskName}\" /F");

    // ── Task creation via XML ─────────────────────────────────────────────────

    private static bool CreateTaskViaXml(string exe)
    {
        // Use the SID so the task is tied to this user regardless of
        // domain/machine name formatting differences.
        var sid = WindowsIdentity.GetCurrent().User!.Value;

        // SecurityElement.Escape handles any XML-special chars in the exe path
        // (theoretical — Windows paths cannot contain < > & " in practice).
        var xmlExe = SecurityElement.Escape(exe)!;

        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Starts SFTP Net Drive at logon without a UAC prompt.</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{sid}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{sid}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Hidden>false</Hidden>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{xmlExe}</Command>
                </Exec>
              </Actions>
            </Task>
            """;

        var tempXml = Path.Combine(Path.GetTempPath(), "SftpNetDrive_startup.xml");
        try
        {
            // Task Scheduler requires UTF-16 LE with BOM when importing via /XML.
            File.WriteAllText(tempXml, xml, Encoding.Unicode);
            return Schtasks($"/Create /XML \"{tempXml}\" /TN \"{TaskName}\" /F") == 0;
        }
        catch { return false; }
        finally
        {
            try { File.Delete(tempXml); } catch { }
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static int Schtasks(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow  = true,
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
            })!;
            p.WaitForExit(8000);
            return p.ExitCode;
        }
        catch { return -1; }
    }
}
