using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class DevRunStatusWriteFailureTests : SyntheticSlotFixture
{
    private void StatusWritesThrow() =>
        _devRuns.Setup(x => x.UpdateIfMatched(It.IsAny<Expression<Func<DomainDevRun, bool>>>(), It.IsAny<UpdateDefinition<DomainDevRun>>()))
                .ThrowsAsync(new TimeoutException("status write timed out"));

    private void LaunchThrows(Exception exception) =>
        _devLauncher
            .SetupSequence(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<int>()))
            .Throws(exception)
            .Returns(new SyntheticLaunchResult(TestProcess.Launched(4321), "profile", "mission"));

    [Fact]
    public async Task BadModPathsWhoseFailedStatusWriteThrows_StillReportsTheMissingPaths_AndReleasesTheSlot()
    {
        StatusWritesThrow();
        LaunchThrows(new InvalidModPathException(["/mods/@gone"]));
        var sut = DevRuns();

        var result = sut.Trigger("diag_log 1;", ["/mods/@gone"], null);

        result.Outcome.Should().Be(DevRunTriggerOutcome.BadModPaths);
        result.MissingPaths.Should().Equal("/mods/@gone");
        await WaitForRelease();
        sut.Trigger("diag_log 2;", [], null).Outcome.Should().Be(DevRunTriggerOutcome.Started);
    }

    [Fact]
    public async Task LaunchFailureWhoseFailedStatusWriteThrows_RethrowsTheLaunchError_AndReleasesTheSlot()
    {
        StatusWritesThrow();
        LaunchThrows(new InvalidOperationException("launcher broke"));
        var sut = DevRuns();

        var trigger = () => sut.Trigger("diag_log 1;", [], null);

        trigger.Should().Throw<InvalidOperationException>().WithMessage("launcher broke");
        await WaitForRelease();
        sut.Trigger("diag_log 2;", [], null).Outcome.Should().Be(DevRunTriggerOutcome.Started);
    }

    [Fact]
    public async Task FinishWhoseStatusWriteThrows_StillClosesTheRun_AndReleasesTheSlot()
    {
        var dedicated = TestProcess.Launched(4321);
        Sight(4321, ProcessSight.Present, dedicated.Tracked);
        _processes.Setup(x => x.FindProcessById(4321)).Callback(() => Sight(4321, ProcessSight.Absent)).Returns((System.Diagnostics.Process)null);
        LaunchDevRun(new SyntheticLaunchResult(dedicated, "profile", "mission"));
        var sut = DevRuns();
        var runId = sut.Trigger("diag_log 1;", [], null).RunId;
        StatusWritesThrow();

        var finish = () => sut.FinishAsync(runId, "result delivery failed");

        await finish.Should().ThrowAsync<TimeoutException>();
        await WaitUntilAsync(() => _gate.CurrentRunId is null);
        sut.Trigger("diag_log 2;", [], null).Outcome.Should().Be(DevRunTriggerOutcome.Started);
    }
}
