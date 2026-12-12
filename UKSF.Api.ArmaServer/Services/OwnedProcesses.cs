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

public static class OwnedProcesses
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

    public static TrackedProcess Track(this IProcessUtilities processUtilities, int processId) =>
        StartTimeOf(processUtilities.FindProcessById(processId)) is { } startedAt ? new TrackedProcess(processId, startedAt) : null;

    internal static OwnedProcessProbe Probe(this IProcessUtilities processUtilities, TrackedProcess tracked)
    {
        if (tracked is null)
        {
            return new OwnedProcessProbe(OwnedProcessState.Gone, null);
        }

        var process = processUtilities.FindProcessById(tracked.ProcessId);
        if (process is null)
        {
            return new OwnedProcessProbe(OwnedProcessState.Gone, null);
        }

        try
        {
            if (process.HasExited)
            {
                return new OwnedProcessProbe(OwnedProcessState.Gone, null);
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return new OwnedProcessProbe(OwnedProcessState.Unknown, null);
        }

        var started = StartTimeOf(process);
        if (started is null)
        {
            return new OwnedProcessProbe(OwnedProcessState.Unknown, null);
        }

        return started == tracked.StartedAt ? new OwnedProcessProbe(OwnedProcessState.Matches, process) : new OwnedProcessProbe(OwnedProcessState.Gone, null);
    }

    public static Process TryOpen(this IProcessUtilities processUtilities, TrackedProcess tracked) =>
        processUtilities.Probe(tracked) is { State: OwnedProcessState.Matches, Process: { } process } ? process : null;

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
