using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticHostAdmissionTests : SyntheticHostFixture
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneInstanceHoldsARunWhileTheOtherAsksForTheOtherKind_ExactlyOneIsAdmittedUntilTheRunEnds(bool prodHoldsTheDevRun)
    {
        var prod = Instance("Production");
        var dev = Instance("Development");
        var (holderUnit, held, asked) = prodHoldsTheDevRun
            ? (ProdMain, (Func<bool>)(() => prod.DevRun() == DevRunTriggerOutcome.Started), (Func<bool>)(() => dev.Export() == TriggerOutcome.Started))
            : (DevMain, () => dev.Export() == TriggerOutcome.Started, () => prod.DevRun() == DevRunTriggerOutcome.Started);

        held().Should().BeTrue();
        asked().Should().BeFalse();

        _systemctl.Started.Should().Equal(holderUnit);
        _systemctl.Set(holderUnit, FakeUnitState.Inactive);
        await WaitUntilAsync(asked);
        _systemctl.Started.Should().HaveCount(2);
    }

    [Theory]
    [InlineData("Development", "Production", ProdMain)]
    [InlineData("Production", "Development", DevMain)]
    public async Task InstanceRestartsWhileThePeersRunIsLive_NeitherStopsItNorAdmitsBesideIt(string restarting, string peer, string peerUnit)
    {
        var owner = Instance(peer);
        owner.Export().Should().Be(TriggerOutcome.Started);

        var restarted = await RestartAsync(restarting);

        await WaitUntilAsync(() => restarted.Export() != TriggerOutcome.Unavailable);
        restarted.Export().Should().Be(TriggerOutcome.AlreadyRunning);
        restarted.DevRun().Should().Be(DevRunTriggerOutcome.AlreadyRunning);
        _systemctl.Stops.Should().BeEmpty();
        _systemctl.Started.Should().Equal(peerUnit);

        _systemctl.Set(peerUnit, FakeUnitState.Inactive);
        await WaitUntilAsync(() => restarted.Export() == TriggerOutcome.Started);
    }

    [Fact]
    public async Task InstanceRestartsWithItsOwnRunLive_StopsOnlyItsOwnUnitsAndAdmitsOnceTheyAreInactive()
    {
        _systemctl.Set(ProdMain, FakeUnitState.Active);
        _systemctl.Set(ProdHeadlessClient, FakeUnitState.Active);
        _systemctl.Set(RegularServer, FakeUnitState.Active);
        _systemctl.StopsTakeEffect = false;
        _devRuns.Setup(x => x.Get(It.IsAny<Func<DomainDevRun, bool>>())).Returns([new DomainDevRun { Id = "interrupted", Status = DevRunStatus.Running }]);

        var prod = await RestartAsync("Production");

        await WaitUntilAsync(() => _systemctl.Stops.Contains(ProdMain) && _systemctl.Stops.Contains(ProdHeadlessClient));
        prod.DevRun().Should().Be(DevRunTriggerOutcome.Unavailable);
        Instance("Development").Export().Should().Be(TriggerOutcome.AlreadyRunning);
        _devRuns.Verify(x => x.Update("interrupted", It.IsAny<Expression<Func<DomainDevRun, DevRunStatus>>>(), DevRunStatus.FailedLaunch), Times.Never);

        _systemctl.Set(ProdMain, FakeUnitState.Inactive);
        _systemctl.Set(ProdHeadlessClient, FakeUnitState.Failed);
        await WaitUntilAsync(() => prod.DevRun() == DevRunTriggerOutcome.Started);
        _devRuns.Verify(x => x.Update("interrupted", It.IsAny<Expression<Func<DomainDevRun, DevRunStatus>>>(), DevRunStatus.FailedLaunch), Times.Once);
        _systemctl.Stops.Should().NotContain(RegularServer).And.OnlyContain(unit => unit.StartsWith("uksf-arma@synthetic-production-"));
    }

    [Fact]
    public async Task RegularTimestampUnits_AreNeverStoppedAndNeverHoldAdmission()
    {
        _systemctl.Set(RegularServer, FakeUnitState.Active);
        var prod = Instance("Production");

        prod.DevRun().Should().Be(DevRunTriggerOutcome.Started);
        await prod.DevRuns.FinishAsync(prod.Gate.CurrentRunId);
        await WaitUntilAsync(() => prod.Gate.CurrentRunId is null);
        await RestartAsync("Production");

        _systemctl.Stops.Should().Equal(ProdMain);
        _systemctl.StateOf(RegularServer).Should().Be(FakeUnitState.Active);
        prod.Export().Should().Be(TriggerOutcome.Started);
    }

    [Theory]
    [InlineData(FakeUnitState.Queued)]
    [InlineData(FakeUnitState.Activating)]
    public async Task StartTimesOutAfterSystemdAcceptedIt_HoldsAdmissionOnBothInstancesUntilTheUnitIsInactive(FakeUnitState accepted)
    {
        var prod = Instance("Production");
        var dev = Instance("Development");
        _systemctl.StartTimesOutAs = accepted;
        _systemctl.StopsTakeEffect = false;

        FluentActions.Invoking(() => prod.DevRun()).Should().Throw<TimeoutException>();
        _systemctl.StartTimesOutAs = null;

        await WaitUntilAsync(() => _systemctl.Stops.Contains(ProdMain));
        prod.DevRun().Should().Be(DevRunTriggerOutcome.AlreadyRunning);
        dev.Export().Should().Be(TriggerOutcome.AlreadyRunning);
        _systemctl.Started.Should().Equal(ProdMain);

        _systemctl.Set(ProdMain, FakeUnitState.Inactive);
        await WaitUntilAsync(() => prod.Gate.CurrentRunId is null);
        dev.Export().Should().Be(TriggerOutcome.Started);
    }

    [Theory]
    [InlineData(FakeUnitState.Active, true)]
    [InlineData(FakeUnitState.Activating, false)]
    [InlineData(FakeUnitState.Failed, false)]
    public async Task HeadlessClient_StartsUnderItsFixedNameOnlyWhileTheMainUnitIsActive(FakeUnitState main, bool starts)
    {
        var prod = Instance("Production");
        prod.DevRun().Should().Be(DevRunTriggerOutcome.Started);
        var runId = prod.Gate.CurrentRunId;
        _systemctl.Set(ProdMain, main);

        await prod.DevRuns.AppendLogAsync(runId, DevRunLauncher.MissionRunningLogLine);

        _systemctl.Started.Should().Equal(starts ? [ProdMain, ProdHeadlessClient] : [ProdMain]);
    }

    [LinuxFact]
    public async Task HostLock_IsExclusiveAcrossProcesses()
    {
        var prod = Instance("Production");
        var held = HostLockHolder.Hold(HostLock);
        try
        {
            prod.DevRun().Should().Be(DevRunTriggerOutcome.Unavailable);
            _systemctl.Started.Should().BeEmpty();
        }
        finally
        {
            held.Release();
        }

        int? probeExit = null;
        _systemctl.OnStart = _ => probeExit = HostLockHolder.TryOnce(HostLock);
        prod.DevRun().Should().Be(DevRunTriggerOutcome.Started);
        probeExit.Should().Be(1);
        _systemctl.OnStart = null;
        _systemctl.Set(ProdMain, FakeUnitState.Inactive);
        await WaitUntilAsync(() => prod.Gate.CurrentRunId is null);
        HostLockHolder.TryOnce(HostLock).Should().Be(0);
    }
}
