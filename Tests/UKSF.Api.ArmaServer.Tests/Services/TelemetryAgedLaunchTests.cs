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
public sealed class TelemetryAgedLaunchTests : GameServerProcessManagerTestBase
{
    private static readonly DateTimeOffset Now = new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("dedi")]
    [InlineData("hc1")]
    public async Task AgedUncopiedLaunch_StaysInPlaceAndWarnsByName(string slot)
    {
        using var support = Open(new MovableClock(Now));
        var (record, folder, segment) = Plant(support, slot, Now.UtcDateTime.AddDays(-30), true);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        File.ReadAllText(segment).Should().Be(TelemetryFixSupport.Body("aged"));
        File.Exists(Path.Combine(Path.GetDirectoryName(segment)!, "unexpected")).Should().BeTrue();
        support.Service.Launches.All().Single().Copied.Should().BeFalse();
        Aged(warnings, record).Should().ContainSingle().Which.Message.Should().Contain(folder);
    }

    [Fact]
    public async Task YoungerUncopiedLaunch_StaysWithoutAgedWarning()
    {
        using var support = Open(new MovableClock(Now));
        var (record, folder, segment) = Plant(support, "dedi", Now.UtcDateTime.AddDays(-29), true);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeTrue();
        File.Exists(segment).Should().BeTrue();
        support.Service.Launches.All().Single().Copied.Should().BeFalse();
        Aged(warnings, record).Should().BeEmpty();
    }

    [Fact]
    public async Task AgedWarning_IsLoggedOncePerDay()
    {
        var clock = new MovableClock(Now);
        using var support = Open(clock);
        var (record, _, _) = Plant(support, "dedi", Now.UtcDateTime.AddDays(-31), true);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);
        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);
        Aged(warnings, record).Should().HaveCount(1);

        clock.Value = Now.AddDays(1);
        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);
        Aged(warnings, record).Should().HaveCount(2);
    }

    [Fact]
    public async Task AgedLaunchThatCopies_IsDeletedWithoutAgedWarning()
    {
        using var support = Open(new MovableClock(Now));
        var (record, folder, _) = Plant(support, "dedi", Now.UtcDateTime.AddDays(-31), false);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeFalse();
        support.Service.Launches.All().Single().Copied.Should().BeTrue();
        Aged(warnings, record).Should().BeEmpty();
    }

    [Fact]
    public async Task AgedLaunchStillRunning_IsNotTouchedOrWarned()
    {
        using var support = Open(new MovableClock(Now));
        var (record, folder, segment) = Plant(support, "dedi", Now.UtcDateTime.AddDays(-31), true);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Matches, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeTrue();
        File.Exists(segment).Should().BeTrue();
        support.Service.Launches.All().Single().Copied.Should().BeFalse();
        Aged(warnings, record).Should().BeEmpty();
    }

    internal static IEnumerable<Exception> Aged(IEnumerable<Exception> warnings, TelemetryLaunchRecord record) =>
        warnings.Where(x => x.Message.Contains("has not been copied", StringComparison.Ordinal) && x.Message.Contains(record.LaunchId, StringComparison.Ordinal));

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
        File.WriteAllText(segment, TelemetryFixSupport.Body("aged"));
        if (incomplete) File.WriteAllText(Path.Combine(producer, "unexpected"), "retain me");
        support.Service.Launches.Save(record);
        return (record, folder, segment);
    }

    private TelemetryFixSupport Open(TimeProvider clock)
    {
        var home = Path.Combine(Path.GetTempPath(), "aged-test-" + Guid.NewGuid().ToString("N"));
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
            clock: clock
        );
    }

    private sealed class MovableClock(DateTimeOffset value) : TimeProvider
    {
        public DateTimeOffset Value { get; set; } = value;
        public override DateTimeOffset GetUtcNow() => Value;
    }
}
