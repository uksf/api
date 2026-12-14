using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticHeadlessClientHandoffTests : SyntheticHostFixture
{
    private static string Unit(string environment, string name) => $"uksf-arma@synthetic-{environment.ToLowerInvariant()}-{name}.service";

    private bool Live(string unit) => _systemctl.StateOf(unit) is FakeUnitState.Active or FakeUnitState.Activating or FakeUnitState.Queued;

    [Theory]
    [InlineData("Production", "Development")]
    [InlineData("Development", "Production")]
    public async Task MainExitsWhileItsApprovedHeadlessClientIsPaused_TheOtherInstanceNeverRunsBesideIt(string holder, string other)
    {
        var owner = Instance(holder);
        var peer = Instance(other);
        var main = Unit(holder, "main");
        var headlessClient = Unit(holder, "hc0");
        var peerMain = Unit(other, "main");
        owner.DevRun().Should().Be(DevRunTriggerOutcome.Started);
        var runId = owner.Gate.CurrentRunId;
        var overlaps = new List<string>();
        TriggerOutcome? askedDuringThePause = null;
        _systemctl.OnStart = unit =>
        {
            if (unit == peerMain && Live(headlessClient)) overlaps.Add(unit);
            if (unit != headlessClient) return;
            _systemctl.Set(main, FakeUnitState.Inactive);
            askedDuringThePause = peer.Export();
        };

        await owner.DevRuns.AppendLogAsync(runId, DevRunLauncher.MissionRunningLogLine);
        _systemctl.OnStart = unit =>
        {
            if (Live(headlessClient)) overlaps.Add(unit);
        };

        askedDuringThePause.Should().NotBe(TriggerOutcome.Started);
        (Live(headlessClient) && Live(peerMain)).Should().BeFalse();
        await WaitUntilAsync(() => peer.Export() == TriggerOutcome.Started);
        _systemctl.Stops.Should().Contain(headlessClient);
        overlaps.Should().BeEmpty();
        _systemctl.Started.Where(Live).Should().Equal(peerMain);
    }
}
