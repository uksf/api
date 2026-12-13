using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryQuarantineTests : GameServerProcessManagerTestBase
{
    private static readonly DateTimeOffset Now = new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("dedi")]
    [InlineData("hc1")]
    public async Task AgedUncopiedLaunch_IsQuarantinedWhole(string slot)
    {
        using var support = Open();
        var (record, folder, _) = Plant(support, slot, Now.UtcDateTime.AddDays(-30), true);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeFalse();
        support.Service.Launches.All().Single().Copied.Should().BeTrue();
        var quarantine = Path.Combine(support.Home, "telemetry-quarantine");
        var moved = Directory.GetFiles(quarantine, "seg.open", SearchOption.AllDirectories).Should().ContainSingle().Subject;
        File.ReadAllText(moved).Should().Be(TelemetryFixSupport.Body("quarantine"));
        Directory.GetFiles(quarantine, "unexpected", SearchOption.AllDirectories).Should().ContainSingle();
        warnings.Should().Contain(x => x.Message.Contains(record.LaunchId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task YoungerUncopiedLaunch_RemainsPendingAndIntact()
    {
        using var support = Open();
        var (_, folder, segment) = Plant(support, "dedi", Now.UtcDateTime.AddDays(-29), true);

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, _ => { }, CancellationToken.None);

        Directory.Exists(folder).Should().BeTrue();
        File.Exists(segment).Should().BeTrue();
        support.Service.Launches.All().Single().Copied.Should().BeFalse();
        Directory.Exists(Path.Combine(support.Home, "telemetry-quarantine")).Should().BeFalse();
    }

    [Fact]
    public async Task FailedMove_LeavesLaunchPendingAndLogsItsError()
    {
        using var support = Open();
        var (record, folder, segment) = Plant(support, "dedi", Now.UtcDateTime.AddDays(-31), true);
        File.WriteAllText(Path.Combine(support.Home, "telemetry-quarantine"), "block directory creation");
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeTrue();
        File.Exists(segment).Should().BeTrue();
        support.Service.Launches.All().Single().Copied.Should().BeFalse();
        warnings.Should().Contain(x => x.Message.Contains(record.LaunchId, StringComparison.Ordinal) && x.InnerException is IOException);
    }

    [Fact]
    public async Task SuccessfullyCopiedLaunch_IsDeletedNotQuarantined()
    {
        using var support = Open();
        var (_, folder, _) = Plant(support, "dedi", Now.UtcDateTime.AddDays(-31), false);

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, _ => { }, CancellationToken.None);

        Directory.Exists(folder).Should().BeFalse();
        support.Service.Launches.All().Single().Copied.Should().BeTrue();
        Directory.Exists(Path.Combine(support.Home, "telemetry-quarantine")).Should().BeFalse();
    }

    private static (TelemetryLaunchRecord Record, string Folder, string Segment) Plant(
        TelemetryFixSupport support,
        string slot,
        DateTime started,
        bool incomplete
    )
    {
        var record = new TelemetryLaunchRecord
        {
            ServerId = "s1",
            Slot = slot,
            LaunchId = "launch1",
            ProcessId = 42,
            StartedAt = started,
            BootId = "boot",
            StartTicks = 10,
            SpoolRoot = support.Spool
        };
        var folder = Path.Combine(support.Spool, "v3", record.ServerId, slot, record.LaunchId);
        var producer = Path.Combine(folder, "run-1", "7");
        Directory.CreateDirectory(producer);
        var segment = Path.Combine(producer, "seg.open");
        File.WriteAllText(segment, TelemetryFixSupport.Body("quarantine"));
        if (incomplete) File.WriteAllText(Path.Combine(producer, "unexpected"), "retain me");
        support.Service.Launches.Save(record);
        return (record, folder, segment);
    }

    private TelemetryFixSupport Open()
    {
        var home = Path.Combine(Path.GetTempPath(), "quarantine-test-" + Guid.NewGuid().ToString("N"));
        var spool = Path.Combine(home, "spool");
        return new TelemetryFixSupport(
            new TelemetryFixParts
            {
                Context = _mockContext,
                Servers = _servers,
                Helpers = _mockHelpers,
                Process = _mockProcessUtilities,
                Http = _mockHttpClientFactory,
                Hub = _mockServersHub,
                Missions = _mockMissionsService,
                Rpt = _mockRptLogService,
                Stats = _mockMissionStatsService,
                Capture = _mockOpSessionCaptureService,
                Variables = _mockVariablesService,
                Logger = _mockLogger
            },
            spool,
            spool,
            home: home,
            clock: new FixedClock()
        );
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
