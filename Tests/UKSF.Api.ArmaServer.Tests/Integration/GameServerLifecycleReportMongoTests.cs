using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerLifecycleReportMongoTests : GameServerLifecycleReportHarness
{
    private static readonly DateTime EntryAt = new(2026, 12, 18, 18, 0, 1, DateTimeKind.Utc);
    private static readonly DateTime DrainAt = new(2026, 12, 18, 18, 0, 9, DateTimeKind.Utc);

    [Theory]
    [InlineData("entry", "goal", "drain")]
    [InlineData("goal", "entry", "drain")]
    [InlineData("drain", "goal", "entry")]
    public async Task GoalUpgrade_BeforeOrAfterTheEntry_LeavesOneRestartShutdownThenShutdownDrain(string first, string second, string third)
    {
        var harness = await Start();
        var events = new Dictionary<string, GameServerEvent>
        {
            ["entry"] = Phase("run-a", 7, "2026-12-18T18:00:01.000Z", "restart", "shutdown"),
            ["goal"] = Goal("run-a", 8, "2026-12-18T18:00:05.000Z", "shutdown"),
            ["drain"] = Phase("run-a", 9, "2026-12-18T18:00:09.000Z", "shutdown", "drain")
        };

        foreach (var name in new[] { first, second, third })
        {
            await harness.Handler.HandleEventAsync(events[name]);
        }

        var read = (await harness.Reader.ReadAsync()).Single();
        read.Phases.Select(phase => $"{phase.Goal}:{phase.Phase}:{phase.At:HH:mm:ss}").Should().Equal("restart:shutdown:18:00:01", "shutdown:drain:18:00:09");
        (read.Run, read.Goal, read.Phase, read.PhaseAt).Should().Be(("run-a", "shutdown", "drain", DrainAt));
    }

    [Fact]
    public async Task SameTimestampEntries_KeepSourceOrder_AndADuplicateIsIgnored()
    {
        var harness = await Start();
        const string At = "2026-12-18T18:00:01.000Z";

        await harness.Handler.HandleEventAsync(Phase("run-a", 4, At, "end", "drain"));
        await harness.Handler.HandleEventAsync(Phase("run-a", 2, At, "end", "freeze"));
        await harness.Handler.HandleEventAsync(Phase("run-a", 3, At, "end", "capture"));
        await harness.Handler.HandleEventAsync(Phase("run-a", 2, At, "end", "freeze"));

        var read = (await harness.Reader.ReadAsync()).Single();
        read.Phases.Select(phase => phase.Phase).Should().Equal("freeze", "capture", "drain");
        (read.Phase, read.PhaseAt).Should().Be(("drain", EntryAt));
        LifecycleSignals.Should().Be(3);
    }

    [Fact]
    public async Task NewRunProducerOpen_BeforeItsMissionStarted_Survives()
    {
        var harness = await Start();
        await harness.Handler.HandleEventAsync(Phase("run-a", 1, "2026-12-18T18:00:01.000Z", "restart", "admitStop"));

        await harness.Handler.HandleEventAsync(Producer("run-b", 1, "2026-12-18T18:05:02.000Z", 1, "role", "server"));
        await harness.Handler.HandleEventAsync(MissionStarted("run-b", "2026-12-18T18:05:00.000Z"));

        var read = (await harness.Reader.ReadAsync()).Single();
        read.Run.Should().Be("run-b");
        read.Phases.Should().BeEmpty();
        read.ReportedProducers.Select(producer => $"{producer.Id}:{producer.Role}:{producer.Seal}:{producer.Departed}").Should().Equal("1:server::False");
    }

    [Fact]
    public async Task NewRunPhase_BeforeItsMissionStarted_Survives()
    {
        var harness = await Start();
        await harness.Handler.HandleEventAsync(Producer("run-a", 1, "2026-12-18T18:00:01.000Z", 1, "role", "server"));

        await harness.Handler.HandleEventAsync(Goal("run-b", 1, "2026-12-18T18:05:01.000Z", "shutdown"));
        await harness.Handler.HandleEventAsync(Phase("run-b", 2, "2026-12-18T18:05:01.000Z", "shutdown", "admitStop"));
        await harness.Handler.HandleEventAsync(MissionStarted("run-b", "2026-12-18T18:05:00.000Z"));

        var read = (await harness.Reader.ReadAsync()).Single();
        (read.Run, read.Goal, read.Phase).Should().Be(("run-b", "shutdown", "admitStop"));
        read.ReportedProducers.Should().BeEmpty();
    }

    [Fact]
    public async Task OldRunPhaseAndProducerUpdate_AfterTheSwitch_ChangeNothing()
    {
        var harness = await Start();
        await harness.Handler.HandleEventAsync(Producer("run-a", 1, "2026-12-18T18:00:01.000Z", 1, "role", "server"));
        await harness.Handler.HandleEventAsync(MissionStarted("run-b", "2026-12-18T18:05:00.000Z"));
        await harness.Handler.HandleEventAsync(Producer("run-b", 1, "2026-12-18T18:05:02.000Z", 1, "role", "server"));
        var signals = LifecycleSignals;

        await harness.Handler.HandleEventAsync(Phase("run-a", 9, "2026-12-18T18:00:30.000Z", "end", "drain"));
        await harness.Handler.HandleEventAsync(Producer("run-a", 10, "2026-12-18T18:00:31.000Z", 1, "seal", "failed"));
        await harness.Handler.HandleEventAsync(MissionStarted("run-a", "2026-12-18T18:00:00.000Z"));

        var read = (await harness.Reader.ReadAsync()).Single();
        (read.Run, read.Goal).Should().Be(("run-b", ""));
        read.Phase.Should().BeNull();
        read.Phases.Should().BeEmpty();
        read.ReportedProducers.Select(producer => $"{producer.Id}:{producer.Role}:{producer.Seal}").Should().Equal("1:server:");
        LifecycleSignals.Should().Be(signals);
    }

    [Fact]
    public async Task GoalChanges_KeepTheHighestSequence()
    {
        var harness = await Start();

        await harness.Handler.HandleEventAsync(Goal("run-a", 5, "2026-12-18T18:00:05.000Z", "shutdown"));
        await harness.Handler.HandleEventAsync(Goal("run-a", 2, "2026-12-18T18:00:02.000Z", "restart"));

        (await harness.Reader.ReadAsync()).Single().Goal.Should().Be("shutdown");
    }
}
