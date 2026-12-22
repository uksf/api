using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Tests;
using Xunit.Sdk;

[assembly: OwnedSightings]

namespace UKSF.Api.ArmaServer.Tests;

[AttributeUsage(AttributeTargets.Assembly)]
public sealed class OwnedSightingsAttribute : BeforeAfterTestAttribute
{
    public override void Before(MethodInfo methodUnderTest)
    {
        HostSightings.Begin();
        OwnedProcesses.SightingReader.Value ??= HostSightings.Read;
    }
}

internal static class HostSightings
{
    private static readonly AsyncLocal<HashSet<int>> Allowed = new();
    private static readonly AsyncLocal<Func<int, ProcessSighting>> Host = new();

    public static void Begin() => Allowed.Value ??= [];

    public static int Allow(int processId)
    {
        var allowed = Allowed.Value ??= [];
        lock (allowed)
        {
            allowed.Add(processId);
        }

        return processId;
    }

    public static int Allow(Process process) => Allow(process.Id);

    public static List<int> SpyReportingEveryPidLive()
    {
        var reads = new List<int>();
        Host.Value = processId =>
        {
            lock (reads)
            {
                reads.Add(processId);
            }

            return new ProcessSighting(ProcessSight.Present, DateTime.UtcNow, "spy-boot", 1);
        };
        return reads;
    }

    public static ProcessSighting Read(int processId) => IsAllowed(processId) ? (Host.Value ?? OwnedProcesses.ReadHost)(processId) : new ProcessSighting(ProcessSight.Absent);

    private static bool IsAllowed(int processId)
    {
        if (Allowed.Value is not { } allowed)
        {
            return false;
        }

        lock (allowed)
        {
            return allowed.Contains(processId);
        }
    }
}
