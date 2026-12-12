using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace UKSF.Api.ArmaServer.Telemetry;

internal static class TelemetryDiskSync
{
    internal static Action<string> Sync = SyncDirectories;

    public static void SyncDirectories(string root)
    {
        var parent = Path.GetDirectoryName(root);
        if (!string.IsNullOrEmpty(parent) && File.Exists(parent)) throw new IOException("Cannot sync a path under a regular file");
        if (!OperatingSystem.IsLinux()) return;
        var directory = new DirectoryInfo(root);
        while (directory is not null)
        {
            FsyncDirectory(directory.FullName);
            directory = directory.Parent;
        }
    }

    private static void FsyncDirectory(string path)
    {
        var fd = open(path, 0x10000);
        if (fd < 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            if (fsync(fd) != 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        finally
        {
            close(fd);
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int open(string path, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int fsync(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);
}
