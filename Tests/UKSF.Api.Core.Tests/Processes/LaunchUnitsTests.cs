using System;
using System.Diagnostics;
using System.IO;
using FluentAssertions;
using UKSF.Api.Core.Processes;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Core.Tests.Processes;

public sealed class LaunchUnitsTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 10, 17, 5, 9, 42);
    private readonly FakeSystemctl _systemctl = new();
    private readonly TempDirectory _server = new("uksf-unit-server");

    public void Dispose()
    {
        _systemctl.Dispose();
        _server.Dispose();
    }

    private string Launch(string profile = "DevRun_ab")
    {
        var unit = LaunchUnits.Named("synthetic-production-main");
        _systemctl.Units.Launch(unit, _server.Combine("arma3server_x64"), $"-profiles={_server.Combine(profile)}", ProcessPriorityClass.Normal, Now);
        return unit;
    }

    [Theory]
    [InlineData(FakeUnitState.Queued, LaunchUnitState.Running)]
    [InlineData(FakeUnitState.Activating, LaunchUnitState.Running)]
    [InlineData(FakeUnitState.Active, LaunchUnitState.Running)]
    [InlineData(FakeUnitState.Inactive, LaunchUnitState.Gone)]
    [InlineData(FakeUnitState.Failed, LaunchUnitState.Gone)]
    [InlineData(FakeUnitState.QueryError, LaunchUnitState.Unknown)]
    public void Query_IsGoneOnlyForAnInactiveOrFailedUnitWithNoQueuedJob(FakeUnitState state, LaunchUnitState expected)
    {
        _systemctl.Set("uksf-arma@x.service", state);

        _systemctl.Units.Query("uksf-arma@x.service").Should().Be(expected);
    }

    [Fact]
    public void Query_OfAUnitSystemdDoesNotKnow_IsGone()
    {
        _systemctl.Units.Query("uksf-arma@never.service").Should().Be(LaunchUnitState.Gone);
    }

    [Theory]
    [InlineData("LoadState=loaded\nActiveState=inactive")]
    [InlineData("LoadState=loaded\nJob=")]
    [InlineData("ActiveState=inactive\nJob=")]
    [InlineData("LoadState=loaded\nActiveState=maintenance\nJob=")]
    [InlineData("")]
    public void Query_WithAnIncompleteOrUnrecognisedAnswer_IsUnknown(string answer)
    {
        new LaunchUnits(_ => answer, _systemctl.SpecDirectory).Query("uksf-arma@x.service").Should().Be(LaunchUnitState.Unknown);
    }

    [Fact]
    public void Launch_WritesTheSpecBeforeStartAndReturnsTheMainPid()
    {
        string specAtStart = null;
        _systemctl.OnStart = unit => specAtStart = File.ReadAllText(Path.Combine(_systemctl.SpecDirectory, unit["uksf-arma@".Length..^".service".Length]));

        var unit = LaunchUnits.NewUnit(Now);
        var pid = _systemctl.Units.Launch(unit, _server.Combine("arma3server_x64"), "-port=2302", ProcessPriorityClass.Normal, Now);

        pid.Should().Be(4242);
        unit.Should().MatchRegex("^uksf-arma@20261110170509042-[0-9a-f]{8}\\.service$");
        specAtStart.Should()
                   .Be($"{_server.Path}\0{_server.Combine("arma3server_x64_2026-11-10_17-05-09-042.rpt")}\0{_server.Combine("arma3server_x64")}\0-port=2302\0");
    }

    [Theory]
    [InlineData(FakeUnitState.Queued)]
    [InlineData(FakeUnitState.Activating)]
    public void StartTimeoutAfterSystemdAcceptedTheJob_LeavesTheUnitRunningUntilItIsStopped(FakeUnitState accepted)
    {
        _systemctl.StartTimesOutAs = accepted;

        FluentActions.Invoking(() => Launch()).Should().Throw<TimeoutException>();

        var unit = _systemctl.Started.Should().ContainSingle().Subject;
        _systemctl.Units.Query(unit).Should().Be(LaunchUnitState.Running);
        _systemctl.Units.Stop(unit);
        _systemctl.Units.Query(unit).Should().Be(LaunchUnitState.Gone);
    }

    [Fact]
    public void FailedMainPidQueryAfterAStart_ThrowsWhileTheUnitStaysRunning()
    {
        _systemctl.MainPidFails = true;

        FluentActions.Invoking(() => Launch()).Should().Throw<InvalidOperationException>();

        _systemctl.Units.Query(_systemctl.Started.Should().ContainSingle().Subject).Should().Be(LaunchUnitState.Running);
    }

    [Fact]
    public void List_ReturnsEveryMatchingUnitWhateverItsStateOrJobColumn()
    {
        _systemctl.Set("uksf-arma@synthetic-production-main.service", FakeUnitState.Queued);
        _systemctl.Set("uksf-arma@synthetic-production-hc0.service", FakeUnitState.Failed);
        _systemctl.Set("uksf-arma@synthetic-development-main.service", FakeUnitState.Activating);
        _systemctl.Set("uksf-arma@20261110170509042-01234567.service", FakeUnitState.Active);

        _systemctl.Units.List("synthetic-production-*")
                  .Should()
                  .BeEquivalentTo(["uksf-arma@synthetic-production-main.service", "uksf-arma@synthetic-production-hc0.service"]);
        _systemctl.Units.List("synthetic-*").Should().HaveCount(3);
    }

    [Fact]
    public void List_ParsesTheUnitNameFromRealSystemctlOutputWithAJobColumn()
    {
        var output = """
                     uksf-arma@synthetic-a-main.service  loaded active   running       fix8 probe synthetic-a-main
                     uksf-arma@synthetic-x-queued.service loaded inactive dead    start fix8 probe synthetic-x-queued
                     """;

        new LaunchUnits(_ => output, _systemctl.SpecDirectory).List("synthetic-*")
                                                              .Should()
                                                              .Equal("uksf-arma@synthetic-a-main.service", "uksf-arma@synthetic-x-queued.service");
    }

    [Theory]
    [InlineData(FakeUnitState.Active, true)]
    [InlineData(FakeUnitState.Activating, false)]
    [InlineData(FakeUnitState.Queued, false)]
    [InlineData(FakeUnitState.Failed, false)]
    [InlineData(FakeUnitState.QueryError, false)]
    public void IsActive_OnlyForAnActiveUnitWithNoJob(FakeUnitState state, bool expected)
    {
        _systemctl.Set("uksf-arma@x.service", state);

        _systemctl.Units.IsActive("uksf-arma@x.service").Should().Be(expected);
    }
}
