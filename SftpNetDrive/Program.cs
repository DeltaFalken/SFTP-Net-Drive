using System.Security.Principal;
using SftpNetDrive.Models;
using SftpNetDrive.Services;

namespace SftpNetDrive;

// Headless background process. Explorer talks to it through the network
// provider DLL (SftpNetDriveNP) over a per-user named pipe.
internal static class Program
{
    static void Main(string[] args)
    {
        // Installer hooks: register / remove the per-user logon task, then exit.
        if (args.Contains(StartupService.RegisterStartupArg, StringComparer.OrdinalIgnoreCase))
        {
            StartupService.Enable();
            return;
        }
        if (args.Contains(StartupService.UnregisterStartupArg, StringComparer.OrdinalIgnoreCase))
        {
            StartupService.Disable();
            return;
        }

        // One instance per user (SID-scoped, so several users can run it side by side).
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        using var mutex = new Mutex(true, $"SftpNetDrive_BG_{sid}", out bool isFirst);
        if (!isFirst) return;

        var mounts = new MountService();
        new PipeServer(mounts, sid).Start();
        KeepDrivesMountedAsync(mounts).GetAwaiter().GetResult();
    }

    // Mounts every stored drive that is not mounted: once at start, then every
    // 30 s, so drives that failed at logon (network not ready yet) or were lost
    // later come back on their own. Mounted drives are left alone. A drive the
    // user disconnects in Explorer is removed from the registry and stays off.
    private static async Task KeepDrivesMountedAsync(MountService mounts)
    {
        while (true)
        {
            foreach (var (letter, uncPath) in MountRegistry.GetAll())
            {
                if (mounts.GetStatus(letter) != MountStatus.Unmounted) continue;
                var spec = ConnectionSpec.Parse(letter, uncPath);
                if (spec is null) continue;

                var (ok, err) = await mounts.MountAsync(spec);
                Log.Write($"Mount {letter} {uncPath}: {(ok ? "OK" : "failed: " + err)}");
            }
            await Task.Delay(TimeSpan.FromSeconds(30));
        }
    }
}
