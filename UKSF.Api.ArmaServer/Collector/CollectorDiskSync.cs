using System.ComponentModel;
using System.Runtime.InteropServices;

namespace UKSF.Api.ArmaServer.Collector;

internal static class CollectorDiskSync
{
    public static void SyncDirectories(string root, string runId, string producerPath)
    {
        if (!OperatingSystem.IsLinux()) return;
        Sync(producerPath);
        Sync(Path.Combine(root, runId));
        var directory = new DirectoryInfo(root);
        while (directory is not null)
        {
            Sync(directory.FullName);
            directory = directory.Parent;
        }
    }

    private static void Sync(string path)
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
