using System.ComponentModel;
using System.Diagnostics;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Services;

public static class OwnedProcesses
{
    public static DateTime CanonicalStartTime(DateTime time)
    {
        var utc = time.ToUniversalTime();
        return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }

    public static DateTime? StartTimeOf(Process process)
    {
        try
        {
            if (process is null)
            {
                return null;
            }

            return OperatingSystem.IsLinux() ? LinuxProcessStartTime.Read(process.Id) : CanonicalStartTime(process.StartTime);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    public static TrackedProcess Track(this IProcessUtilities processUtilities, int processId) =>
        StartTimeOf(processUtilities.FindProcessById(processId)) is { } startedAt ? new TrackedProcess(processId, startedAt) : null;

    public static Process TryOpen(this IProcessUtilities processUtilities, TrackedProcess tracked)
    {
        if (tracked is null)
        {
            return null;
        }

        var process = processUtilities.FindProcessById(tracked.ProcessId);
        try
        {
            return process is { HasExited: false } && StartTimeOf(process) == tracked.StartedAt ? process : null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    public static bool TryKill(this IProcessUtilities processUtilities, TrackedProcess tracked)
    {
        if (processUtilities.TryOpen(tracked) is not { } process)
        {
            return false;
        }

        processUtilities.KillProcess(process);
        return true;
    }
}
