using DokanNet;
using DokanNet.Logging;
using SftpNetDrive.FileSystem;
using SftpNetDrive.Models;

namespace SftpNetDrive.Services;

public class MountService
{
    private readonly Dictionary<string, ActiveMount> _mounts = [];  // key = drive letter ("Z")
    private readonly object _lock = new();

    public MountStatus GetStatus(string letter)
    {
        lock (_lock)
            return _mounts.TryGetValue(Norm(letter), out var m) ? m.Status : MountStatus.Unmounted;
    }

    public async Task<(bool Success, string? Error)> MountAsync(ConnectionSpec spec, CancellationToken ct = default)
    {
        var key   = Norm(spec.Letter);
        var mount = new ActiveMount(spec);
        lock (_lock)
        {
            if (_mounts.ContainsKey(key)) return (true, null); // mounted or connecting
            _mounts[key] = mount;
        }

        var secret = CredentialService.Load(spec.Letter) ?? "";

        mount.Thread = new Thread(() =>
        {
            try
            {
                using var fs    = new SftpDokanFs(spec, secret);
                using var dokan = new Dokan(new NullLogger());
                mount.Dokan = dokan;

                using var instance = new DokanInstanceBuilder(dokan)
                    .ConfigureOptions(opt =>
                    {
                        opt.Options    = DokanOptions.NetworkDrive;
                        opt.MountPoint = $"{spec.Letter}:";
                        // Dokan UNCName must be exactly \Server\Share (2 components);
                        // the remote sub path lives in SftpDokanFs.
                        var uncParts = spec.UncPath.TrimStart('\\').Split('\\', 3);
                        opt.UNCName  = @"\" + uncParts[0] + @"\" + uncParts[1];
                        opt.AllocationUnitSize = 512;
                        opt.SectorSize         = 512;
                    })
                    .Build(fs);

                mount.Status = MountStatus.Mounted;
                mount.Ready.TrySetResult((true, null));
                instance.WaitForFileSystemClosed(uint.MaxValue);
                Log.Write($"Drive {spec.Letter}: unmounted");
            }
            catch (Exception ex)
            {
                Log.Write($"Drive {spec.Letter}: {ex.GetType().Name}: {ex.Message}");
                mount.Ready.TrySetResult((false, ex.Message));
            }
            finally
            {
                // Only remove our own entry, never a newer mount of the same letter.
                lock (_lock)
                    if (_mounts.TryGetValue(key, out var cur) && cur == mount)
                        _mounts.Remove(key);
            }
        })
        {
            IsBackground = true,
            Name = $"SFTP-{spec.Letter}:",
        };
        mount.Thread.Start();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try { return await mount.Ready.Task.WaitAsync(timeout.Token); }
        catch (OperationCanceledException) { return (false, "Connection timed out."); }
    }

    public void Unmount(string letter)
    {
        ActiveMount? mount;
        lock (_lock) _mounts.TryGetValue(Norm(letter), out mount);
        if (mount?.Dokan is null) return;

        try { mount.Dokan.RemoveMountPoint($"{mount.Spec.Letter}:"); } catch { }
        // Wait until the mount thread is done so a following mount starts clean.
        mount.Thread?.Join(TimeSpan.FromSeconds(10));
    }

    private static string Norm(string letter) => letter.TrimEnd(':').ToUpperInvariant();

    private sealed class ActiveMount(ConnectionSpec spec)
    {
        public ConnectionSpec Spec { get; } = spec;
        public volatile MountStatus Status = MountStatus.Connecting;
        public Thread? Thread { get; set; }
        public Dokan?  Dokan  { get; set; }
        public TaskCompletionSource<(bool, string?)> Ready { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
