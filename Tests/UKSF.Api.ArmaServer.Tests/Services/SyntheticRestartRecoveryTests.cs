using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticRestartRecoveryTests : SyntheticRestartFixture
{
    private void StartDevRunThenStopApi()
    {
        DevRunLaunches();
        DevRuns().Trigger("diag_log 1;", [], null).Outcome.Should().Be(DevRunTriggerOutcome.Started);
        StopApi();
    }

    private void StartExportThenStopApi()
    {
        ExportLaunches();
        Exports().Trigger("5.0.0").Outcome.Should().Be(TriggerOutcome.Started);
        StopApi();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OccupancyUnreadableAtStartup_RefusesBothTriggersUntilMongoReturnsAndTheProcessIsGone(bool devRun)
    {
        if (devRun) StartDevRunThenStopApi();
        else StartExportThenStopApi();
        var survivor = devRun ? Dedicated.ProcessId : Export.ProcessId;
        _occupancy.FailingReads = int.MaxValue;

        var api = await RestartAsync();

        await RecoveryLoggedError(api);
        DevRunTrigger(api).Should().Be(DevRunTriggerOutcome.Unavailable);
        ExportTrigger(api).Should().Be(TriggerOutcome.Unavailable);
        _occupancy.FailingReads = 0;
        await WaitUntilAsync(() => api.Processes.Invocations.Any(x => x.Method.Name == nameof(IProcessUtilities.KillProcess)));
        await ExpectRefusedUntilExit(api, survivor);
        api.Processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Once);
    }

    [Fact]
    public async Task OneFailedRead_RecoveryRetriesAndThenATriggerStarts()
    {
        _occupancy.FailingReads = 1;
        _occupancy.ReadsOpen.Reset();

        var api = await RestartAsync();

        await WaitUntilAsync(() => _occupancy.Reads >= 2);
        ExportTrigger(api).Should().Be(TriggerOutcome.Unavailable);
        _occupancy.ReadsOpen.Set();
        await WaitUntilAsync(() => ExportTrigger(api) == TriggerOutcome.Started);
        api.Logger.Verify(x => x.LogError(It.IsAny<Exception>()), Times.Once);
    }

    [Fact]
    public async Task ProcessesThatCannotBeEnumerated_KeepTheRecordAndTheGateClosedWithOneErrorLog()
    {
        StartDevRunThenStopApi();
        var enumerable = false;

        var api = await RestartAsync(() => enumerable ? CommandLines() : throw new InvalidOperationException("process table unreadable"));

        await RecoveryLoggedError(api);
        ExpectBothTriggersRefused(api);
        _occupancy.Records.Should().ContainSingle().Which.Marker.Should().StartWith("DevRun_");
        api.Logger.Verify(x => x.LogError(It.IsAny<Exception>()), Times.Once);
        api.Processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
        enumerable = true;
        await ExpectRefusedUntilExit(api, Dedicated.ProcessId);
    }
}
