using Microsoft.Win32;

namespace SftpNetDriveNP;

/// <summary>
/// Reads the per-user mount table from HKCU so the WNP DLL can answer
/// NPGetConnection queries without round-tripping to the background EXE.
/// </summary>
internal static class MountRegistry
{
    private const string KeyPath = @"Software\SftpNetDrive\Mounts";

    internal static string? GetRemote(string letter)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue(Norm(letter)) as string;
        }
        catch { return null; }
    }

    private static string Norm(string letter) =>
        letter.TrimEnd(':').ToUpperInvariant();
}
