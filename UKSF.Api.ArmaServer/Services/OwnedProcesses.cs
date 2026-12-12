using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Services;

internal enum OwnedProcessState
{
    Matches,
    Gone,
    Unknown
}

internal readonly record struct OwnedProcessProbe(OwnedProcessState State, Process Process);

public static partial class OwnedProcesses
{
    internal static readonly AsyncLocal<Func<Process, DateTime?>> StartTimeReader = new();

    public static DateTime CanonicalStartTime(DateTime time)
    {
        var utc = time.ToUniversalTime();
        return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }

    public static DateTime? StartTimeOf(Process process) => StartTimeReader.Value is { } read ? read(process) : ReadStartTime(process);

    internal static DateTime? ReadStartTime(Process process)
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

    public static TrackedProcess Track(this IProcessUtilities processUtilities, int processId)
    {
        var process = processUtilities.FindProcessById(processId);
        if (StartTimeOf(process) is not { } startedAt)
        {
            return null;
        }

        if (!OperatingSystem.IsLinux())
        {
            return new TrackedProcess(processId, startedAt);
        }

        var probe = LinuxProcessStartTime.Probe(process.Id);
        return probe.Kind == ProcRead.Ok && probe.Identity is { } live
            ? new TrackedProcess(processId, startedAt, live.BootId, live.StartTicks)
            : new TrackedProcess(processId, startedAt);
    }

    public static Process TryOpen(this IProcessUtilities processUtilities, TrackedProcess tracked)
    {
        if (tracked is null)
        {
            return null;
        }

        var process = processUtilities.FindProcessById(tracked.ProcessId);
        if (process is null)
        {
            return null;
        }

        try
        {
            if (process.HasExited)
            {
                return null;
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return null;
        }

        var started = StartTimeOf(process);
        return started is null || started != tracked.StartedAt ? null : process;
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
