using System;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.ResourceMonitor;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public class RunTrackerTests
{
    private static readonly DateTime T0 = new(2026, 12, 5, 19, 2, 0, DateTimeKind.Utc);

    private static ArmaSample Managed(string label, string role = ArmaRoles.Server) =>
        new()
        {
            Series = $"gs:{label}",
            Label = label,
            Run = ArmaClassifier.OpRunKey,
            Managed = true,
            Role = role
        };

    private static ArmaSample Untracked(string label) =>
        new()
        {
            Series = $"/srv/rigs/altisops:{label}",
            Label = label,
            Run = "/srv/rigs/altisops",
            Role = ArmaRoles.Server
        };

    [Fact]
    public void An_op_run_lists_its_servers_and_ends_15_minutes_after_the_last_managed_server()
    {
        var tracker = new RunTracker([]);
        var opened = tracker.Update(T0, [Managed("Main"), Managed("Main HC 1", ArmaRoles.HeadlessClient)]).Single();
        tracker.Update(T0.AddMinutes(30), [Managed("Main"), Managed("Secondary")]);

        tracker.Update(T0.AddMinutes(44), []);
        opened.End.Should().BeNull();
        var ended = tracker.Update(T0.AddMinutes(45), []).Single();

        ended.Should().BeSameAs(opened);
        ended.Should()
        .BeEquivalentTo(
            new
            {
                Kind = RunKinds.Op,
                Label = "Op Sat 05 Dec 19:02: Main, Secondary",
                Start = T0,
                End = (DateTime?)T0.AddMinutes(45)
            }
        );
        ended.ExpireAt.Should().Be(T0.AddMinutes(45) + RunTracker.Retention);
    }

    [Fact]
    public void An_untracked_run_ends_when_its_last_process_exits_and_reopens_if_it_returns_within_15_minutes()
    {
        var tracker = new RunTracker([]);
        var run = tracker.Update(T0, [Untracked("Main"), Untracked("Jarvis")]).Single();
        tracker.Update(T0.AddSeconds(2), []).Should().ContainSingle().Which.End.Should().Be(T0);

        tracker.Update(T0.AddMinutes(10), [Untracked("Friday")]).Single().Should().BeSameAs(run);
        run.End.Should().BeNull();
        run.Label.Should().Be("untracked Arma: altisops: Main, Jarvis, Friday");

        tracker.Update(T0.AddMinutes(11), []);
        tracker.Update(T0.AddMinutes(40), [Untracked("Main")]).Single().Id.Should().NotBe(run.Id);
    }

    [Fact]
    public void An_open_run_refreshes_last_seen_and_expiry_each_minute()
    {
        var tracker = new RunTracker([]);
        tracker.Update(T0, [Untracked("Main")]);

        tracker.Update(T0.AddSeconds(30), [Untracked("Main")]).Should().BeEmpty();
        tracker.Update(T0.AddSeconds(60), [Untracked("Main")]).Single().ExpireAt.Should().Be(T0.AddSeconds(60) + RunTracker.Retention);
    }

    [Fact]
    public void After_a_restart_a_stored_open_run_continues_while_its_processes_live_and_otherwise_closes_from_its_last_arma()
    {
        var live = new ResourceRun
        {
            Id = "a",
            Kind = RunKinds.Untracked,
            RunKey = "/srv/rigs/altisops",
            Start = T0,
            LastArma = T0.AddHours(1),
            LastSeen = T0.AddHours(1)
        };
        var gone = new ResourceRun
        {
            Id = "b",
            Kind = RunKinds.Op,
            RunKey = ArmaClassifier.OpRunKey,
            Start = T0,
            LastArma = T0.AddHours(1),
            LastSeen = T0.AddHours(1)
        };
        var tracker = new RunTracker([live, gone]);

        var changed = tracker.Update(T0.AddDays(3), [Untracked("Main")]);

        changed.Single(run => run.Id == "b").End.Should().Be(T0.AddHours(1) + RunTracker.Tail);
        changed.Single(run => run.Id == "a").End.Should().BeNull();
        tracker.Open.Should().ContainSingle().Which.Id.Should().Be("a");
    }
}
