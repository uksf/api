using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;

namespace UKSF.Api.ArmaServer.Tests;

internal static class TestProcess
{
    public static DateTime? StartedAt(Process process) => OwnedProcesses.Track(process.Id)?.StartedAt;

    public static TrackedProcess Of(Process process) => OwnedProcesses.Track(process.Id);

    public static LaunchedProcess Launched(int processId) => new(processId, new TrackedProcess(processId, DateTime.UnixEpoch, "test-boot", -1));

    public static List<TrackedProcess> Sight(params TrackedProcess[] processes)
    {
        var live = new List<TrackedProcess>(processes);
        OwnedProcesses.SightingReader.Value = processId =>
        {
            lock (live)
            {
                return live.FirstOrDefault(x => x.ProcessId == processId) is { } seen
                    ? new ProcessSighting(ProcessSight.Present, seen.StartedAt, seen.BootId, seen.StartTicks)
                    : new ProcessSighting(ProcessSight.Absent);
            }
        };
        return live;
    }

    public static void Exit(this List<TrackedProcess> live, int processId)
    {
        lock (live)
        {
            live.RemoveAll(x => x.ProcessId == processId);
        }
    }

    public static Process Exited()
    {
        var process = Process.Start(OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd", "/c exit") : new ProcessStartInfo("true"))!;
        process.WaitForExit();
        return process;
    }

    public static TrackedProcess Current() => Of(Process.GetCurrentProcess());

    public static TrackedProcess Reused(TrackedProcess live) => live with { StartedAt = live.StartedAt.AddMinutes(-10), StartTicks = live.StartTicks - 60000 };

    public static void Assign(DomainGameServer server, TrackedProcess tracked)
    {
        server.ProcessId = tracked.ProcessId;
        server.ProcessStartedAt = tracked.StartedAt;
        server.ProcessBootId = tracked.BootId;
        server.ProcessStartTicks = tracked.StartTicks;
    }
}
