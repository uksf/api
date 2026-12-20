using System;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class OwnedSightingsTests
{
    private const int FakeProcessId = 1234;

    [Fact]
    public void AnUnregisteredPid_ReadsAsGoneWithoutTouchingTheHost()
    {
        var hostReads = HostSightings.SpyReportingEveryPidLive();

        OwnedProcesses.Probe(new TrackedProcess(FakeProcessId, default)).Should().Be(OwnedProcessState.Gone);
        OwnedProcesses.Track(FakeProcessId).Should().BeNull();
        OwnedProcesses.Track(Environment.ProcessId).Should().BeNull();

        hostReads.Should().BeEmpty();
    }

    [Fact]
    public void ARegisteredPid_ReadsFromTheHostReader()
    {
        var hostReads = HostSightings.SpyReportingEveryPidLive();
        HostSightings.Allow(FakeProcessId);

        OwnedProcesses.Track(FakeProcessId).Should().NotBeNull();

        hostReads.Should().Equal(FakeProcessId);
    }

    [Fact]
    public async Task APidRegisteredInsideAnAsyncHelper_StaysRegisteredForTheTest()
    {
        var hostReads = HostSightings.SpyReportingEveryPidLive();

        await RegisterThenYield(FakeProcessId);

        OwnedProcesses.Track(FakeProcessId).Should().NotBeNull();
        hostReads.Should().Equal(FakeProcessId);
    }

    private static async Task RegisterThenYield(int processId)
    {
        HostSightings.Allow(processId);
        await Task.Yield();
    }

    [Fact]
    public void ATestsOwnReader_WinsOverTheHost()
    {
        var hostReads = HostSightings.SpyReportingEveryPidLive();
        HostSightings.Allow(FakeProcessId);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Unreadable);

        OwnedProcesses.Probe(new TrackedProcess(FakeProcessId, default)).Should().Be(OwnedProcessState.Unknown);

        hostReads.Should().BeEmpty();
    }

    [Fact]
    public void TheTestProcess_ReadsFromTheRealHostOnceRegistered()
    {
        var current = TestProcess.Current();

        current.Should().NotBeNull();
        OwnedProcesses.Probe(current).Should().Be(OwnedProcessState.Matches);
    }

    [Fact]
    public async Task AChildProcess_ReadsFromTheRealHostOnlyOnceRegistered()
    {
        using var child = Process.Start(OperatingSystem.IsWindows() ? new ProcessStartInfo("ping", "-n 30 127.0.0.1") : new ProcessStartInfo("sleep", "30"))!;
        try
        {
            OwnedProcesses.Track(child.Id).Should().BeNull();

            var tracked = TestProcess.Of(child);

            tracked.Should().NotBeNull();
            OwnedProcesses.Probe(tracked).Should().Be(OwnedProcessState.Matches);
        }
        finally
        {
            child.Kill();
            await child.WaitForExitAsync();
        }
    }
}
