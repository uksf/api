using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerLifecycleStopPhaseMongoTests : GameServerLifecycleReportHarness
{
    private static readonly string[] Names = ["goal", "shutdown", "submitted", "delivered", "close"];

    public static IEnumerable<object[]> Orders => Enumerable.Range(0, 120).Select(order => new object[] { string.Join(',', Arrange(order)) });

    private static IEnumerable<string> Arrange(int order)
    {
        var remaining = Names.ToList();
        while (remaining.Count > 0)
        {
            var (rest, index) = Math.DivRem(order, remaining.Count);
            yield return remaining[index];
            remaining.RemoveAt(index);
            order = rest;
        }
    }

    private static GameServerEvent[] Messages(string names, string goal = "shutdown") => names.Split(',').Select(name => Message(name, goal)).ToArray();

    private static GameServerEvent Message(string name, string goal = "shutdown") =>
        name switch
        {
            "goal"      => Goal("run-a", 1, "2026-12-18T18:00:01.000Z", goal),
            "drain"     => Phase("run-a", 2, "2026-12-18T18:00:02.000Z", goal, "drain"),
            "shutdown"  => Phase("run-a", 3, "2026-12-18T18:00:03.000Z", goal, "shutdown"),
            "queued"    => Persistence(4, "working", "queued"),
            "submitted" => Persistence(5, "working", "submitted"),
            "delivered" => Persistence(6, "done", "delivered"),
            "unsaved"   => Persistence(6, "done", "unsaved"),
            "timeout"   => Persistence(6, "failed", "timeout"),
            "telemetry" => Participant("run-a", 7, "2026-12-18T18:00:07.000Z", "telemetry", "shutdown", "done", ""),
            "captured"  => Participant("run-a", 8, "2026-12-18T18:00:08.000Z", "persistence", "capture", "done", ""),
            "close"     => Phase("run-a", 9, "2026-12-18T18:00:09.000Z", goal, "close"),
            "ended"     => Event("mission_ended", "2026-12-18T18:00:10.000Z", ("sessionId", "run-a"), ("saved", true)),
            _           => throw new ArgumentOutOfRangeException(nameof(name), name, null)
        };

    private static GameServerEvent Persistence(int sequence, string result, string detail) =>
        Participant("run-a", sequence, $"2026-12-18T18:00:0{sequence}.000Z", "persistence", "shutdown", result, detail);

    private Task<DomainGameServer> Row(Harness harness) => Stored.Find(x => x.Id == harness.Server.Id).SingleAsync();

    private static async Task Send(Harness harness, params GameServerEvent[] events)
    {
        foreach (var item in events)
        {
            await harness.Handler.HandleEventAsync(item);
        }
    }

    private void VerifySaveErrors(int count) =>
        Logger.Verify(x => x.LogError(It.Is<string>(message => message.Contains("without its save stored"))), Times.Exactly(count));

    [Theory]
    [InlineData("goal", StopPhase.Ending)]
    [InlineData("goal,drain", StopPhase.Ending)]
    [InlineData("goal,captured", StopPhase.Ending)]
    [InlineData("goal,shutdown", StopPhase.Saving)]
    [InlineData("goal,shutdown,telemetry", StopPhase.Saving)]
    [InlineData("goal,shutdown,queued", StopPhase.Saving)]
    [InlineData("goal,shutdown,submitted", StopPhase.Delivering)]
    [InlineData("goal,shutdown,delivered", StopPhase.Delivering)]
    [InlineData("goal,shutdown,unsaved", StopPhase.Delivering)]
    [InlineData("goal,shutdown,timeout", StopPhase.Delivering)]
    [InlineData("goal,shutdown,timeout,close", StopPhase.Stopping)]
    public async Task ShutdownGoal_StoresTheStopPhaseOfTheHighestMatchingRow(string messages, StopPhase expected)
    {
        var harness = await Start();

        await Send(harness, Messages(messages));

        (await Row(harness)).Status.StopPhase.Should().Be(expected);
    }

    [Theory]
    [MemberData(nameof(Orders))]
    public async Task AnyOrderOfArrival_EndsInStoppingWithTheDeliveredSave(string messages)
    {
        var harness = await Start();

        await Send(harness, Messages(messages));

        var row = await Row(harness);
        (row.Status.StopPhase, row.LastSaveReport.Outcome).Should().Be((StopPhase.Stopping, "delivered"));
    }

    [Fact]
    public async Task SubmittedSave_BeforeTheShutdownPhaseEntry_StaysDelivering()
    {
        var harness = await Start();

        await Send(harness, Messages("goal,submitted"));
        var enteredAt = (await Row(harness)).Status.StopPhaseEnteredAt;
        await Send(harness, Message("shutdown"));

        var status = (await Row(harness)).Status;
        enteredAt.Should().NotBeNull();
        (status.StopPhase, status.StopPhaseEnteredAt).Should().Be((StopPhase.Delivering, enteredAt));
    }

    [Theory]
    [InlineData("restart")]
    [InlineData("end")]
    public async Task OtherGoal_StoresTheReportsButNeitherStopPhaseNorSave(string goal)
    {
        var harness = await Start();

        await Send(harness, Messages("goal,shutdown,submitted,timeout,close", goal));

        var row = await Row(harness);
        (row.Status.StopPhase, row.Status.StopRequestedAt).Should().Be((StopPhase.None, null));
        row.LastSaveReport.Should().BeNull();
        VerifySaveErrors(0);
        (await harness.Reader.ReadAsync()).Single().Participants.Should().Equal(new ReportedParticipant("persistence", "shutdown", "failed", "timeout"));
    }

    [Fact]
    public async Task RestartUpgradedDuringItsShutdownPhase_ReportsTheStageAndSaveItMissed()
    {
        var harness = await Start();
        await Send(harness, Messages("goal,shutdown,timeout", "restart"));

        await Send(harness, Goal("run-a", 7, "2026-12-18T18:00:07.000Z", "shutdown"));

        var row = await Row(harness);
        (row.Status.StopPhase, row.LastSaveReport.Outcome).Should().Be((StopPhase.Delivering, "timeout"));
        VerifySaveErrors(1);
    }

    [Fact]
    public async Task DuplicateAndEarlierSequences_KeepTheTerminalReport()
    {
        var harness = await Start();
        await Send(harness, Messages("goal,shutdown,timeout"));
        var signals = LifecycleSignals;
        var savedAt = (await Row(harness)).LastSaveReport.ReportedAt;

        await Send(harness, Messages("delivered,submitted,timeout"));

        (await harness.Reader.ReadAsync()).Single().Participants.Should().Equal(new ReportedParticipant("persistence", "shutdown", "failed", "timeout"));
        var save = (await Row(harness)).LastSaveReport;
        (save.Event, save.Outcome, save.Run, save.ReportedAt).Should().Be(("lifecycle_participant", "timeout", "run-a", savedAt));
        LifecycleSignals.Should().Be(signals);
        VerifySaveErrors(1);
    }

    [Fact]
    public async Task OlderRunMessages_ChangeNothing()
    {
        var harness = await Start();
        await Send(harness, MissionStarted("run-b", "2026-12-18T18:05:00.000Z"));

        await Send(harness, Messages("goal,shutdown,timeout,close"));

        var row = await Row(harness);
        row.Status.StopPhase.Should().Be(StopPhase.None);
        row.LastSaveReport.Should().BeNull();
        var stored = await Database.GetCollection<ServerLifecycleReport>(GameServerLifecycleReports.Collection).Find(x => x.ApiPort == Port).SingleAsync();
        (stored.Run, stored.Goal, stored.Phases.Count, stored.Participants.Count).Should().Be(("run-b", "", 0, 0));
    }

    [Fact]
    public async Task MessageSentBeforeTheProcessStarted_DoesNotAdvanceTheStopPhase()
    {
        var harness = await Start();

        await Send(harness, Goal("run-a", 1, "2026-12-18T16:59:59.000Z", "shutdown"));

        (await Row(harness)).Status.StopPhase.Should().Be(StopPhase.None);
    }

    [Theory]
    [InlineData("delivered", 0)]
    [InlineData("unsaved", 1)]
    [InlineData("timeout", 1)]
    public async Task TerminalSave_IsStoredAndPublished_AndLoggedUnlessDelivered(string outcome, int errors)
    {
        var harness = await Start();

        await Send(harness, Messages($"goal,shutdown,submitted,{outcome}"));

        (await Row(harness)).LastSaveReport.Outcome.Should().Be(outcome);
        Published[^1].Server.LastSaveReport.Outcome.Should().Be(outcome);
        VerifySaveErrors(errors);
    }

    [Theory]
    [InlineData("goal,shutdown,timeout,close,ended")]
    [InlineData("goal,shutdown,ended,timeout,close")]
    public async Task MissionEnded_BeforeOrAfterTheTerminalSave_LeavesTheShutdownOutcome(string messages)
    {
        var harness = await Start(session: "run-a");

        await Send(harness, Messages(messages));

        var row = await Row(harness);
        (row.LastSaveReport.Outcome, row.Status.CurrentMissionSessionId).Should().Be(("timeout", null));
        VerifySaveErrors(1);
    }

    [Fact]
    public async Task RetryOfAStoredMessage_CompletesTheStopPhaseItMissed()
    {
        var harness = await Start();
        await Send(harness, Message("goal"));
        await new GameServerLifecycleReports(Database, SignalHub(Task.CompletedTask)).RecordAsync(
            Port,
            "lifecycle_phase",
            Message("close").Data,
            new DateTime(2026, 12, 18, 18, 0, 9, DateTimeKind.Utc)
        );
        (await Row(harness)).Status.StopPhase.Should().Be(StopPhase.Ending);

        await Send(harness, Message("close"));

        (await Row(harness)).Status.StopPhase.Should().Be(StopPhase.Stopping);
    }

    [Fact]
    public async Task BothMessageStyles_ForOneServer_PassEachPhaseOnceInOrder()
    {
        var harness = await Start();

        await Send(
            harness,
            Message("goal"),
            Event("shutdown_ending", "2026-12-18T18:00:01.000Z"),
            Message("shutdown"),
            Event("shutdown_saving", "2026-12-18T18:00:03.000Z"),
            Event("shutdown_delivering", "2026-12-18T18:00:05.000Z"),
            Message("submitted"),
            Event("shutdown_stopping", "2026-12-18T18:00:09.000Z", ("saveOutcome", "delivered")),
            Message("close")
        );

        var row = await Row(harness);
        (row.Status.StopPhase, row.LastSaveReport.Outcome).Should().Be((StopPhase.Stopping, "delivered"));
        Published.Select(update => update.Server.Status.StopPhase).Should().Equal(StopPhase.Ending, StopPhase.Saving, StopPhase.Delivering, StopPhase.Stopping);
    }

    [Fact]
    public async Task LegacyMessagesAlone_ReachStoppingWithTheirOwnSaveReport()
    {
        var harness = await Start();

        await Send(harness, Event("shutdown_ending", "2026-12-18T18:00:01.000Z"));
        (await Row(harness)).Status.StopPhase.Should().Be(StopPhase.Ending);
        await Send(harness, Event("shutdown_stopping", "2026-12-18T18:00:09.000Z", ("saveOutcome", "lost")));

        var row = await Row(harness);
        (row.Status.StopPhase, row.LastSaveReport.Event, row.LastSaveReport.Outcome).Should().Be((StopPhase.Stopping, "shutdown_stopping", "lost"));
        VerifySaveErrors(1);
    }
}
