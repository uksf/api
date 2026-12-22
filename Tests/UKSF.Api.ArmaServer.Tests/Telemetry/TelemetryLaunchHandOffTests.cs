using System;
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

public sealed class TelemetryLaunchHandOffTests : IDisposable
{
    private const string SyntheticMain = "uksf-arma@synthetic-production-main.service";
    private const string SyntheticHeadlessClient = "uksf-arma@synthetic-production-hc0.service";
    private readonly FakeSystemctl _systemctl = new();
    private readonly TelemetrySpool _spool = new();
    private readonly Mock<IProcessUtilities> _processes = new();
    private int _producer;

    public TelemetryLaunchHandOffTests()
    {
        TestProcess.Sight();
        _processes.Setup(x => x.Units).Returns(_systemctl.Units);
        _spool.Service.Units = _systemctl.Units;
    }

    public void Dispose()
    {
        _systemctl.Dispose();
        _spool.Dispose();
    }

    private string Executable => Path.Combine(_spool.Home, "arma3server_x64");

    private void Start(string slot, string unit) =>
        _spool.Service.Begin("srv", Executable).Start(_processes.Object, Executable, "-port=2302", ProcessPriorityClass.Normal, slot, unit);

    private Task Pass(TelemetryService service = null) => TelemetryPendingCopy.Run(service ?? _spool.Service, CancellationToken.None);

    private async Task RunToExitAndExpectCopied(string unit)
    {
        var record = _spool.Service.Launches.Read().Items.Should().ContainSingle().Subject;
        record.State.Should().Be(TelemetryLaunchState.Started);
        var producer = ++_producer;
        _spool.Write(record, "run", producer, "1.seg.gz", TestSegments.Sealed("run", producer, 1, "kept"));
        await Pass();
        (await _spool.Index.Get("run", producer, 1)).Should().BeNull();

        _systemctl.Set(unit, FakeUnitState.Inactive);
        await Pass();

        (await _spool.Index.Get("run", producer, 1)).Should().NotBeNull();
        Directory.Exists(record.Folder).Should().BeFalse();
        _spool.Service.Launches.Read().Items.Should().BeEmpty();
    }

    [Theory]
    [InlineData("dedi", null, false)]
    [InlineData("hc-0", null, false)]
    [InlineData("dedi", SyntheticMain, false)]
    [InlineData("dedi", SyntheticMain, true)]
    [InlineData("hc-0", SyntheticHeadlessClient, true)]
    public async Task CopierRunsWhileTheIntentIsSavedAndTheUnitIsNotYetStarted_KeepsTheRecordAndCopiesAfterExit(string slot, string unit, bool earlierRun)
    {
        if (earlierRun)
        {
            Start(slot, unit);
            await RunToExitAndExpectCopied(unit);
        }

        TelemetryLaunchRecord[] seenDuringThePause = null;
        _systemctl.OnStart = started =>
        {
            _systemctl.Set(started, FakeUnitState.Inactive);
            Pass().GetAwaiter().GetResult();
            seenDuringThePause = [.. _spool.Service.Launches.Read().Items];
        };

        Start(slot, unit);
        _systemctl.OnStart = null;

        var pausedRecord = seenDuringThePause.Should().ContainSingle().Subject;
        pausedRecord.State.Should().Be(TelemetryLaunchState.Intent);
        pausedRecord.ExitSeenAt.Should().BeNull();
        await RunToExitAndExpectCopied(unit ?? _systemctl.Started.Last());
    }

    [Fact]
    public void StartRefusedBySystemd_RemovesItsOwnIntent()
    {
        _systemctl.OnStart = _ => throw new InvalidOperationException("systemctl start failed: Unit is masked");

        FluentActions.Invoking(() => Start("dedi", SyntheticMain)).Should().Throw<InvalidOperationException>();

        _spool.Service.Launches.Read().Items.Should().BeEmpty();
    }

    [Fact]
    public async Task StartTimesOutWhileSystemdStartsTheUnit_CopiesAfterTheUnitExitsWithoutAnApiRestart()
    {
        _systemctl.StartTimesOutAs = FakeUnitState.Active;

        FluentActions.Invoking(() => Start("dedi", SyntheticMain)).Should().Throw<TimeoutException>();

        await RunToExitAndExpectCopied(SyntheticMain);
    }

    private TelemetryLaunchRecord IntentOf(TelemetryService writer)
    {
        var record = new TelemetryLaunchRecord
        {
            ServerId = "srv",
            LaunchId = Guid.NewGuid().ToString("N"),
            Slot = "dedi",
            Unit = SyntheticMain,
            SpoolRoot = _spool.Spool,
            Instance = writer.InstanceId
        };
        writer.Launches.Save(record);
        return record;
    }

    [Fact]
    public async Task ApiDiesBeforeTheStart_OnlyALaterInstanceRetiresTheIntent()
    {
        _systemctl.Set(SyntheticMain, FakeUnitState.Inactive);
        IntentOf(_spool.Service);

        await Pass();
        _spool.Service.Launches.Read().Items.Should().ContainSingle();

        var restarted = _spool.Restarted();
        restarted.Units = _systemctl.Units;
        restarted.Start([]);
        await Pass(restarted);

        restarted.Launches.Read().Items.Should().BeEmpty();
    }

    [Fact]
    public async Task ApiDiesAfterSystemdAcceptedTheStartBeforeRecordingIt_ALaterInstanceCopiesOnceTheUnitEnds()
    {
        var record = IntentOf(_spool.Service);
        _systemctl.Set(SyntheticMain, FakeUnitState.Active);
        _spool.Write(record, "run", 1, "1.seg.gz", TestSegments.Sealed("run", 1, 1, "kept"));
        var restarted = _spool.Restarted();
        restarted.Units = _systemctl.Units;
        restarted.Start([]);

        await Pass(restarted);
        (await _spool.Index.Get("run", 1, 1)).Should().BeNull();

        _systemctl.Set(SyntheticMain, FakeUnitState.Failed);
        await Pass(restarted);

        (await _spool.Index.Get("run", 1, 1)).Should().NotBeNull();
        Directory.Exists(record.Folder).Should().BeFalse();
        restarted.Launches.Read().Items.Should().BeEmpty();
    }
}
