using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using SftpNetDrive.Models;

namespace SftpNetDrive.Services;

/// <summary>
/// Per-user named pipe the network provider DLL (running inside Explorer) uses
/// to ask for MOUNT / UNMOUNT. Protocol: one UTF-16 request, one reply.
/// </summary>
public sealed class PipeServer(MountService mounts, string sid)
{
    private readonly string _pipeName = $"SftpNetDrive_NP_{sid}";

    public void Start() => _ = Task.Run(ListenLoop);

    private async Task ListenLoop()
    {
        // Only the owning user may talk to this pipe.
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(sid),
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));

        while (true)
        {
            try
            {
                var pipe = NamedPipeServerStreamAcl.Create(
                    _pipeName, PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
                    0, 0, security);
                await pipe.WaitForConnectionAsync();
                _ = Task.Run(() => HandleClient(pipe));
            }
            catch (Exception ex)
            {
                Log.Write($"Pipe error: {ex.GetType().Name}: {ex.Message}");
                await Task.Delay(1000);
            }
        }
    }

    private async Task HandleClient(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            try
            {
                var buf = new byte[8192];
                int len = await pipe.ReadAsync(buf);
                var response = await ProcessLine(Encoding.Unicode.GetString(buf, 0, len).Trim());
                await pipe.WriteAsync(Encoding.Unicode.GetBytes(response));
                pipe.Flush();
            }
            catch (Exception ex) { Log.Write($"Pipe client error: {ex.Message}"); }
        }
    }

    private async Task<string> ProcessLine(string line)
    {
        var parts = line.Split('\t');
        if (parts.Length < 2) return "ERR\tInvalid command";

        switch (parts[0].ToUpperInvariant())
        {
            case "MOUNT":
            {
                // MOUNT  letter  uncPath  password  [usernameOverride]
                if (parts.Length < 4) return "ERR\tMissing parameters";
                var letter = parts[1].TrimEnd(':').ToUpperInvariant();
                var uncPath = parts[2];
                Log.Write($"Request MOUNT {letter}: {uncPath}");

                if (mounts.GetStatus(letter) == MountStatus.Mounted) return "ALREADY";

                var spec = ConnectionSpec.Parse(letter, uncPath, parts.Length > 4 ? parts[4] : null);
                if (spec is null) return "ERR\tCannot parse UNC path";

                if (!string.IsNullOrEmpty(parts[3]))
                    CredentialService.Save(letter, parts[3]);
                MountRegistry.Set(letter, uncPath);

                var (ok, error) = await mounts.MountAsync(spec);
                if (ok) return "OK";
                MountRegistry.Remove(letter);
                return $"ERR\t{error ?? "Mount failed"}";
            }

            case "UNMOUNT":
            {
                // UNMOUNT  letter | uncPath
                var letter = ResolveLetter(parts[1]);
                Log.Write($"Request UNMOUNT {parts[1]} -> {letter}");
                if (letter is null) return "OK";
                MountRegistry.Remove(letter);   // first, so the watchdog does not remount
                mounts.Unmount(letter);
                CredentialService.Delete(letter);
                return "OK";
            }

            default:
                return "ERR\tUnknown command";
        }
    }

    // NPCancelConnection passes either "Z:" or the UNC path of the connection.
    private static string? ResolveLetter(string name)
    {
        if (!name.StartsWith(@"\\"))
            return name.TrimEnd(':').ToUpperInvariant();
        foreach (var (letter, unc) in MountRegistry.GetAll())
            if (string.Equals(unc.TrimEnd('\\'), name.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return letter.TrimEnd(':');
        return null;
    }
}
