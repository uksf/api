using System.Diagnostics;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Services;

internal enum OwnedProcessState
{
    Matches,
    Gone,
    Unknown
}

public static partial class OwnedProcesses
{
    public static DateTime CanonicalStartTime(DateTime time)
    {
        var utc = time.ToUniversalTime();
        return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }

    public static TrackedProcess Track(int processId)
    {
        if (processId <= 0)
        {
            return null;
        }

        var sighting = ReadSighting(processId);
        return sighting is { Sight: ProcessSight.Present, WallStart: { } startedAt }
            ? new TrackedProcess(processId, startedAt, sighting.BootId, sighting.StartTicks)
            : null;
    }

    internal static OwnedProcessState Probe(TrackedProcess tracked) =>
        tracked is null || tracked.ProcessId <= 0 ? OwnedProcessState.Unknown : Classify(tracked, ReadSighting(tracked.ProcessId));

    public static TrackedProcess Held(LaunchedProcess launched) =>
        launched.Tracked ?? (launched.ProcessId > 0 ? new TrackedProcess(launched.ProcessId, default) : null);

    public static Process KillOwned(this IProcessUtilities processUtilities, TrackedProcess tracked)
    {
        if (Probe(tracked) != OwnedProcessState.Matches)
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
            if (Probe(tracked) != OwnedProcessState.Matches)
            {
                return null;
            }

            processUtilities.KillProcess(process);
            var owned = process;
            process = null;
            return owned;
        }
        finally
        {
            process?.Dispose();
        }
    }

    internal static async Task WaitUntilGoneAsync(IReadOnlyList<TrackedProcess> processes, int pollMs, IUksfLogger logger, string owner)
    {
        var warned = false;
        while (!processes.All(tracked => Probe(tracked) == OwnedProcessState.Gone))
        {
            if (!warned)
            {
                logger.LogWarning(
                    $"{owner} processes {string.Join(", ", processes.Select(x => x.ProcessId))} have not exited; the launch slot stays held until they do"
                );
                warned = true;
            }

            await Task.Delay(pollMs);
        }
    }
}
