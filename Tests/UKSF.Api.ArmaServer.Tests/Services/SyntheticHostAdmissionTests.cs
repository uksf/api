using System;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticHostAdmissionTests : SyntheticHostFixture
{
    [Theory]
    [InlineData("Production", "Development", ProdMain)]
    [InlineData("Development", "Production", DevMain)]
    public async Task OneInstanceHoldsARunWhileTheOtherAsks_ExactlyOneIsAdmittedUntilTheRunEnds(string holder, string asker, string holderUnit)
    {
        var holding = Instance(holder);
        var asking = Instance(asker);

        holding.Export().Should().Be(TriggerOutcome.Started);
        asking.Export().Should().Be(TriggerOutcome.AlreadyRunning);

        _systemctl.Started.Should().Equal(holderUnit);
        _systemctl.Set(holderUnit, FakeUnitState.Inactive);
        await WaitUntilAsync(() => asking.Export() == TriggerOutcome.Started);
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
        var prod = await RestartAsync("Production");

        await WaitUntilAsync(() => _systemctl.Stops.Contains(ProdMain) && _systemctl.Stops.Contains(ProdHeadlessClient));
        prod.Export().Should().Be(TriggerOutcome.Unavailable);
        Instance("Development").Export().Should().Be(TriggerOutcome.AlreadyRunning);
        _exports.Verify(
            x => x.UpdateAllMatched(It.IsAny<Expression<Func<DomainGameDataExport, bool>>>(), It.IsAny<UpdateDefinition<DomainGameDataExport>>()),
            Times.Never
        );

        _systemctl.Set(ProdMain, FakeUnitState.Inactive);
        _systemctl.Set(ProdHeadlessClient, FakeUnitState.Failed);
        await WaitUntilAsync(() => prod.Export() == TriggerOutcome.Started);
        _exports.Verify(
            x => x.UpdateAllMatched(It.IsAny<Expression<Func<DomainGameDataExport, bool>>>(), It.IsAny<UpdateDefinition<DomainGameDataExport>>()),
            Times.Once
        );
        _systemctl.Stops.Should().NotContain(RegularServer).And.OnlyContain(unit => unit.StartsWith("uksf-arma@synthetic-production-"));
    }

    [Fact]
    public async Task RegularTimestampUnits_AreNeverStoppedAndNeverHoldAdmission()
    {
        _systemctl.Set(RegularServer, FakeUnitState.Active);
        var prod = Instance("Production");

        prod.Export().Should().Be(TriggerOutcome.Started);
        _systemctl.Set(ProdMain, FakeUnitState.Inactive);
        await WaitUntilAsync(() => prod.Gate.CurrentRunId is null);
        await RestartAsync("Production");

        _systemctl.Stops.Should().NotContain(RegularServer);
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

        FluentActions.Invoking(() => prod.Export()).Should().Throw<TimeoutException>();
        _systemctl.StartTimesOutAs = null;

        await WaitUntilAsync(() => _systemctl.Stops.Contains(ProdMain));
        prod.Export().Should().Be(TriggerOutcome.AlreadyRunning);
        dev.Export().Should().Be(TriggerOutcome.AlreadyRunning);
        _systemctl.Started.Should().Equal(ProdMain);

        _systemctl.Set(ProdMain, FakeUnitState.Inactive);
        await WaitUntilAsync(() => prod.Gate.CurrentRunId is null);
        dev.Export().Should().Be(TriggerOutcome.Started);
    }

    [LinuxFact]
    public async Task HostLock_IsExclusiveAcrossProcesses()
    {
        var prod = Instance("Production");
        var held = HostLockHolder.Hold(HostLock);
        try
        {
            prod.Export().Should().Be(TriggerOutcome.Unavailable);
            _systemctl.Started.Should().BeEmpty();
        }
        finally
        {
            held.Release();
        }

        int? probeExit = null;
        _systemctl.OnStart = _ => probeExit = HostLockHolder.TryOnce(HostLock);
        prod.Export().Should().Be(TriggerOutcome.Started);
        probeExit.Should().Be(1);
        _systemctl.OnStart = null;
        _systemctl.Set(ProdMain, FakeUnitState.Inactive);
        await WaitUntilAsync(() => prod.Gate.CurrentRunId is null);
        HostLockHolder.TryOnce(HostLock).Should().Be(0);
    }
}
