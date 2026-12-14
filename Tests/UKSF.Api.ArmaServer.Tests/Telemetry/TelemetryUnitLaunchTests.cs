using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.Core.Processes;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryUnitLaunchTests : IDisposable
{
    private readonly FakeSystemctl _systemctl = new();
    private readonly TelemetrySpool _spool = new();
    private readonly Mock<IProcessUtilities> _processes = new();

    public TelemetryUnitLaunchTests()
    {
        TestProcess.Sight();
        _processes.Setup(x => x.Units).Returns(_systemctl.Units);
    }

    public void Dispose()
    {
        _systemctl.Dispose();
        _spool.Dispose();
    }

    private string Executable => Path.Combine(_spool.Home, "arma3server_x64");

    private LaunchedProcess Start(string slot) =>
        _spool.Service.Begin("srv", Executable).Start(_processes.Object, Executable, "-port=2302", ProcessPriorityClass.Normal, slot);

    [Theory]
    [InlineData("dedi")]
    [InlineData("hc-0")]
    public void TelemetryLaunchInAUnit_RecordsTheUnitBeforeSystemctlStart(string slot)
    {
        List<TelemetryLaunchRecord> recordedAtStart = null;
        _systemctl.OnStart = _ => recordedAtStart = [.. _spool.Service.Launches.Read().Items];

        Start(slot);

        var unit = _systemctl.Started.Should().ContainSingle().Subject;
        unit.Should().MatchRegex("^uksf-arma@[0-9]{17}-[0-9a-f]{8}\\.service$");
        recordedAtStart.Should()
        .ContainSingle()
        .Which.Should()
        .BeEquivalentTo(
            new
            {
                Unit = unit,
                Slot = slot,
                ServerId = "srv"
            }
        );
        _processes.Verify(
            x => x.LaunchManagedProcess(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<ProcessPriorityClass>(),
                It.IsAny<IReadOnlyDictionary<string, string>>()
            ),
            Times.Never
        );
    }

    [Theory]
    [InlineData("dedi", FakeUnitState.Inactive)]
    [InlineData("hc-0", FakeUnitState.Failed)]
    public async Task ApiStopsAfterHandOff_TheRestartedApiCopiesTheLaunchOnlyOnceItsUnitHasEnded(string slot, FakeUnitState ended)
    {
        _systemctl.StartTimesOutAs = FakeUnitState.Active;
        FluentActions.Invoking(() => Start(slot)).Should().Throw<TimeoutException>();
        var unit = _systemctl.Started.Should().ContainSingle().Subject;
        var restarted = _spool.Restarted();
        restarted.Units = _systemctl.Units;
        restarted.Start([]);
        var record = restarted.Launches.Read().Items.Should().ContainSingle().Subject;
        _spool.Write(record, "run", 1, "1.seg.gz", TestSegments.Sealed("run", 1, 1, "kept"));

        await TelemetryPendingCopy.Run(restarted, CancellationToken.None);

        (await _spool.Index.Get("run", 1, 1)).Should().BeNull();
        Directory.Exists(record.Folder).Should().BeTrue();

        _systemctl.Set(unit, ended);
        await TelemetryPendingCopy.Run(restarted, CancellationToken.None);

        (await _spool.Index.Get("run", 1, 1)).Should().NotBeNull();
        Directory.Exists(record.Folder).Should().BeFalse();
        restarted.Launches.Read().Items.Should().BeEmpty();
    }

    [Theory]
    [InlineData("dedi")]
    [InlineData("hc-0")]
    public void RecordWriteFails_NothingIsHandedToSystemd(string slot)
    {
        Directory.CreateDirectory(_spool.State);
        foreach (var path in Directory.EnumerateFileSystemEntries(_spool.State)) File.Delete(path);
        Directory.Delete(_spool.State);
        File.WriteAllText(_spool.State, "not a directory");

        FluentActions.Invoking(() => Start(slot)).Should().Throw<IOException>();

        _systemctl.Started.Should().BeEmpty();
        Directory.EnumerateFiles(_systemctl.SpecDirectory).Should().BeEmpty();
    }

    [Fact]
    public void WithoutTelemetry_TheUnitLaunchKeepsTheProcessPath()
    {
        TelemetryLaunch.Without("srv", Executable).Start(_processes.Object, Executable, "-port=2302", ProcessPriorityClass.Normal, "dedi");

        _systemctl.Started.Should().BeEmpty();
        _processes.Verify(x => x.LaunchManagedProcess(Executable, "-port=2302", ProcessPriorityClass.Normal, null), Times.Once);
    }
}
