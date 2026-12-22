using System.Runtime.InteropServices;

namespace UKSF.Api.Core.Processes;

public static class LinuxProcessPresence
{
    public const int Esrch = 3;
    public const int Eperm = 1;

    public static ProcRead Classify(int killResult, int errno)
    {
        if (killResult == 0 || errno == Eperm)
        {
            return ProcRead.Ok;
        }

        return errno == Esrch ? ProcRead.Missing : ProcRead.Failed;
    }

    public static ProcRead Probe(int processId)
    {
        if (!OperatingSystem.IsLinux() || processId <= 0)
        {
            return ProcRead.Failed;
        }

        return Classify(kill(processId, 0), Marshal.GetLastWin32Error());
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int kill(int pid, int signal);
}
