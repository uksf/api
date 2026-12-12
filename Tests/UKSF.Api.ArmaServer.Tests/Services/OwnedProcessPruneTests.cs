using System;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class OwnedProcessPruneTests
{
    private static readonly DateTime Started = new(2026, 12, 1, 7, 15, 0, DateTimeKind.Utc);

    [Fact]
    public void Probe_NullTrackingEntry_IsUnknown()
    {
        new Mock<IProcessUtilities>().Object.Probe(null).State.Should().Be(OwnedProcessState.Unknown);
    }

    [Fact]
    public void Probe_NegativePid_IsUnknown()
    {
        new Mock<IProcessUtilities>().Object.Probe(new TrackedProcess(-1, Started)).State.Should().Be(OwnedProcessState.Unknown);
    }

    [Fact]
    public void Probe_OmittedPid_IsUnknown_AndDoesNotUseProcessLookup()
    {
        var processes = new Mock<IProcessUtilities>();
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Unreadable);
        try
        {
            processes.Object.Probe(new TrackedProcess(4242, Started)).State.Should().Be(OwnedProcessState.Unknown);
            processes.Verify(x => x.FindProcessById(4242), Times.Never);
        }
        finally
        {
            OwnedProcesses.SightingReader.Value = null;
        }
    }

    [Fact]
    public void Probe_UnreadableStat_IsUnknown()
    {
        var sighting = OwnedProcesses.SightingFrom(LinuxProcessProbe.Failed());

        sighting.Sight.Should().Be(ProcessSight.Unreadable);
        OwnedProcesses.Classify(new TrackedProcess(4242, Started, "boot-a", 100), sighting).Should().Be(OwnedProcessState.Unknown);
    }

    [Fact]
    public void Probe_AbsentPid_IsGone()
    {
        var sighting = OwnedProcesses.SightingFrom(LinuxProcessProbe.Missing());

        sighting.Sight.Should().Be(ProcessSight.Absent);
        OwnedProcesses.Classify(new TrackedProcess(4242, Started, "boot-a", 100), sighting).Should().Be(OwnedProcessState.Gone);
    }

    [Fact]
    public void Probe_SameIncarnationAcrossBtimeStep_IsNotGone()
    {
        var tracked = new TrackedProcess(4242, Started, "boot-a", 16438451);
        var drifted = new ProcessSighting(ProcessSight.Present, Started.AddSeconds(5), "boot-a", 16438451);

        OwnedProcesses.Classify(tracked, drifted).Should().Be(OwnedProcessState.Matches);
    }

    [Fact]
    public void Probe_LegacyTimestampOnlyMismatch_IsUnknown()
    {
        var tracked = new TrackedProcess(4242, Started);
        var observed = new ProcessSighting(ProcessSight.Present, Started.AddMinutes(-10), "boot-a", 16438451);

        OwnedProcesses.Classify(tracked, observed).Should().Be(OwnedProcessState.Unknown);
    }

    [Fact]
    public void Probe_DifferentIncarnation_IsGone()
    {
        var tracked = new TrackedProcess(4242, Started, "boot-a", 100);
        var reused = new ProcessSighting(ProcessSight.Present, Started, "boot-a", 999);

        OwnedProcesses.Classify(tracked, reused).Should().Be(OwnedProcessState.Gone);
    }

    [Fact]
    public void Probe_WindowsWallClockMismatch_IsGone()
    {
        var tracked = new TrackedProcess(4242, Started);
        var reused = new ProcessSighting(ProcessSight.Present, Started.AddMinutes(-10));

        OwnedProcesses.Classify(tracked, reused).Should().Be(OwnedProcessState.Gone);
    }

    [Fact]
    public void Probe_DifferentBootId_IsGone()
    {
        var tracked = new TrackedProcess(4242, Started, "boot-a", 100);
        var rebooted = new ProcessSighting(ProcessSight.Present, Started, "boot-b", 100);

        OwnedProcesses.Classify(tracked, rebooted).Should().Be(OwnedProcessState.Gone);
    }
}
