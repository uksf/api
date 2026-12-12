using System.Diagnostics;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Services;

internal enum ProcessSight
{
    Absent,
    Present,
    Unreadable
}

internal readonly record struct ProcessSighting(ProcessSight Sight, DateTime? WallStart = null, string BootId = null, long? StartTicks = null);

public static partial class OwnedProcesses
{
    internal static readonly AsyncLocal<Func<int, ProcessSighting>> SightingReader = new();

    internal static OwnedProcessProbe Probe(this IProcessUtilities processUtilities, TrackedProcess tracked)
    {
        if (tracked is null || tracked.ProcessId <= 0)
        {
            return new OwnedProcessProbe(OwnedProcessState.Unknown, null);
        }

        return new OwnedProcessProbe(Classify(tracked, ReadSighting(tracked.ProcessId)), null);
    }

    internal static OwnedProcessState Classify(TrackedProcess tracked, ProcessSighting sighting)
    {
        if (tracked is null || tracked.ProcessId <= 0)
        {
            return OwnedProcessState.Unknown;
        }

        return sighting.Sight switch
        {
            ProcessSight.Absent     => OwnedProcessState.Gone,
            ProcessSight.Unreadable => OwnedProcessState.Unknown,
            ProcessSight.Present    => ClassifyPresent(tracked, sighting),
            _                       => OwnedProcessState.Unknown
        };
    }

    internal static ProcessSighting SightingFrom(LinuxProcessProbe probe)
    {
        if (probe.Kind == ProcRead.Missing)
        {
            return new ProcessSighting(ProcessSight.Absent);
        }

        if (probe.Kind != ProcRead.Ok || probe.Identity is not { } live || live.StartTicks < 0 || string.IsNullOrEmpty(live.BootId))
        {
            return new ProcessSighting(ProcessSight.Unreadable);
        }

        return new ProcessSighting(ProcessSight.Present, live.WallTime, live.BootId, live.StartTicks);
    }

    private static OwnedProcessState ClassifyPresent(TrackedProcess tracked, ProcessSighting sighting)
    {
        if (tracked.StartTicks is not null || !string.IsNullOrEmpty(tracked.BootId))
        {
            return ClassifyStoredIdentity(tracked, sighting);
        }

        if (sighting.WallStart is null)
        {
            return OwnedProcessState.Unknown;
        }

        if (sighting.WallStart == tracked.StartedAt)
        {
            return OwnedProcessState.Matches;
        }

        return string.IsNullOrEmpty(sighting.BootId) && sighting.StartTicks is null ? OwnedProcessState.Gone : OwnedProcessState.Unknown;
    }

    private static OwnedProcessState ClassifyStoredIdentity(TrackedProcess tracked, ProcessSighting sighting)
    {
        if (!string.IsNullOrEmpty(tracked.BootId))
        {
            if (string.IsNullOrEmpty(sighting.BootId))
            {
                return OwnedProcessState.Unknown;
            }

            if (sighting.BootId != tracked.BootId)
            {
                return OwnedProcessState.Gone;
            }
        }

        if (tracked.StartTicks is null || sighting.StartTicks is null)
        {
            return OwnedProcessState.Unknown;
        }

        return sighting.StartTicks == tracked.StartTicks ? OwnedProcessState.Matches : OwnedProcessState.Gone;
    }

    private static ProcessSighting ReadSighting(int processId) =>
        SightingReader.Value is { } read ? read(processId) :
        OperatingSystem.IsLinux()        ? ReadLinux(processId) : ReadWindows(processId);

    private static ProcessSighting ReadLinux(int processId) => SightingFrom(LinuxProcessStartTime.Probe(processId));

    private static ProcessSighting ReadWindows(int processId)
    {
        Process process = null;
        try
        {
            process = Process.GetProcessById(processId);
            if (process.HasExited)
            {
                return new ProcessSighting(ProcessSight.Absent);
            }

            return new ProcessSighting(ProcessSight.Present, CanonicalStartTime(process.StartTime));
        }
        catch (ArgumentException)
        {
            return new ProcessSighting(ProcessSight.Absent);
        }
        catch (Exception)
        {
            return new ProcessSighting(ProcessSight.Unreadable);
        }
        finally
        {
            if (process is not null && process.Id != Environment.ProcessId)
            {
                process.Dispose();
            }
        }
    }
}
