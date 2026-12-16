namespace SftpNetDrive.Services;

/// <summary>Appends to %ProgramData%\SftpNetDrive\SVC.log (rotated at 1 MB).</summary>
internal static class Log
{
    private static readonly string Path = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "SftpNetDrive", "SVC.log");
    private static readonly object Gate = new();

    public static void Write(string msg)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                if (File.Exists(Path) && new FileInfo(Path).Length > 1_000_000)
                    File.Move(Path, Path + ".old", overwrite: true);
                File.AppendAllText(Path,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [PID {Environment.ProcessId}] {msg}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
