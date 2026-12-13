using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryAgedLaunchTests : TelemetryAgedTestBase
{
    private static readonly DateTimeOffset Now = new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("dedi")]
    [InlineData("hc1")]
    public async Task ExpiredUncopiedLaunch_IsDeletedAndReportedOnce(string slot)
    {
        using var support = Open(new MovableClock(Now));
        var (record, folder, _) = Plant(support, slot, Now.UtcDateTime.AddDays(-3), true);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);
        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeFalse();
        Directory.Exists(support.Spool).Should().BeTrue();
        support.Service.Launches.All().Single().Copied.Should().BeTrue();
        Deleted(warnings, record).Should().ContainSingle().Which.Message.Should().Contain(folder);
    }

    [Fact]
    public async Task YoungerUncopiedLaunch_StaysAndReportsItsError()
    {
        using var support = Open(new MovableClock(Now));
        var (record, folder, segment) = Plant(support, "dedi", Now.UtcDateTime.AddDays(-2), true);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeTrue();
        File.Exists(segment).Should().BeTrue();
        support.Service.Launches.All().Single().Copied.Should().BeFalse();
        Deleted(warnings, record).Should().BeEmpty();
        Unexpected(warnings).Should().ContainSingle();
    }

    [Fact]
    public async Task RetryErrors_AreReportedOncePerDay()
    {
        var clock = new MovableClock(Now);
        using var support = Open(clock);
        Plant(support, "dedi", Now.UtcDateTime.AddDays(-1), true);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);
        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);
        Unexpected(warnings).Should().HaveCount(1);

        clock.Value = Now.AddDays(1);
        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);
        Unexpected(warnings).Should().HaveCount(2);
    }

    [Fact]
    public async Task ExpiryAfterEarlierErrorSameDay_IsStillReported()
    {
        var clock = new MovableClock(Now);
        using var support = Open(clock);
        var (record, folder, _) = Plant(support, "dedi", Now.UtcDateTime.AddDays(-3).AddHours(1), true);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);
        Directory.Exists(folder).Should().BeTrue();

        clock.Value = Now.AddHours(2);
        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeFalse();
        Deleted(warnings, record).Should().ContainSingle();
    }

    [Fact]
    public async Task ProductionCopy_LogsExpiryAsWarning()
    {
        using var support = Open(new MovableClock(Now));
        var (record, _, _) = Plant(support, "dedi", Now.UtcDateTime.AddDays(-4), true);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);

        await support.Manager.CopyExitedLaunchesAsync();

        _mockLogger.Verify(x => x.LogWarning(It.Is<string>(m => m.Contains("was deleted") && m.Contains(record.LaunchId))), Times.Once);
        _mockLogger.Verify(x => x.LogError(It.IsAny<string>(), It.IsAny<TelemetryLaunchAgedException>()), Times.Never);
    }

    [Fact]
    public async Task ExpiredLaunchThatCopies_IsArchivedNotReportedAsDeleted()
    {
        using var support = Open(new MovableClock(Now));
        var (record, folder, _) = Plant(support, "dedi", Now.UtcDateTime.AddDays(-4), false);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeFalse();
        Directory.GetFiles(support.Store).Should().NotBeEmpty();
        support.Service.Launches.All().Single().Copied.Should().BeTrue();
        Deleted(warnings, record).Should().BeEmpty();
    }

    [Fact]
    public async Task ExpiredLaunchOnUnconfiguredSpoolRoot_IsDeleted()
    {
        using var support = Open(new MovableClock(Now));
        var oldSpool = Path.Combine(support.Home, "old-spool");
        var (record, folder, _) = Plant(support, "dedi", Now.UtcDateTime.AddDays(-4), false, oldSpool);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeFalse();
        Directory.Exists(oldSpool).Should().BeTrue();
        support.Service.Launches.All().Single().Copied.Should().BeTrue();
        Deleted(warnings, record).Should().ContainSingle();
    }

    [Fact]
    public async Task ExpiredLaunchStillRunning_IsNotTouched()
    {
        using var support = Open(new MovableClock(Now));
        var (record, folder, segment) = Plant(support, "dedi", Now.UtcDateTime.AddDays(-4), true);
        var warnings = new List<Exception>();
        var probed = new List<TrackedProcess>();

        await TelemetryPendingCopy.Run(
            support.Service,
            tracked =>
            {
                probed.Add(tracked);
                return OwnedProcessState.Matches;
            },
            warnings.Add,
            CancellationToken.None
        );

        probed.Should().ContainSingle().Which.Should().BeEquivalentTo(record.Identity);
        Directory.Exists(folder).Should().BeTrue();
        File.Exists(segment).Should().BeTrue();
        support.Service.Launches.All().Single().Copied.Should().BeFalse();
        warnings.Should().BeEmpty();
    }

    internal static IEnumerable<Exception> Deleted(IEnumerable<Exception> warnings, TelemetryLaunchRecord record) =>
        warnings.Where(x => x is TelemetryLaunchAgedException &&
                            x.Message.Contains("was deleted", StringComparison.Ordinal) &&
                            x.Message.Contains(record.LaunchId, StringComparison.Ordinal)
        );

    private static IEnumerable<Exception> Unexpected(IEnumerable<Exception> warnings) =>
        warnings.Where(x => x is not TelemetryLaunchAgedException && x.Message.Contains("unexpected", StringComparison.Ordinal));

    internal static (TelemetryLaunchRecord Record, string Folder, string Segment) Plant(
        TelemetryFixSupport support,
        string slot,
        DateTime started,
        bool incomplete,
        string spool = null
    )
    {
        spool ??= support.Spool;
        var record = new TelemetryLaunchRecord
        {
            ServerId = "s1",
            Slot = slot,
            LaunchId = "launch1",
            ProcessId = 42,
            StartedAt = started,
            BootId = "boot",
            StartTicks = 10,
            SpoolRoot = spool
        };
        var folder = Path.Combine(spool, record.ServerId, slot, record.LaunchId);
        var producer = Path.Combine(folder, "run-1", "7");
        Directory.CreateDirectory(producer);
        var segment = Path.Combine(producer, "seg.open");
        File.WriteAllText(segment, TelemetryFixSupport.Body("aged"));
        if (incomplete) File.WriteAllText(Path.Combine(producer, "unexpected"), "retain me");
        support.Service.Launches.Save(record);
        return (record, folder, segment);
    }
}

public abstract class TelemetryAgedTestBase : GameServerProcessManagerTestBase
{
    internal TelemetryFixSupport Open(TimeProvider clock)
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
}

internal sealed class MovableClock(DateTimeOffset value) : TimeProvider
{
    public DateTimeOffset Value { get; set; } = value;
    public override DateTimeOffset GetUtcNow() => Value;
}
