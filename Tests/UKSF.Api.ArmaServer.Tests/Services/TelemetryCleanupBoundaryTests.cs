using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryCleanupBoundaryTests : TelemetryAgedTestBase
{
    private static readonly DateTimeOffset Now = new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ExpiredLaunchHoldingAnInstallationSpool_IsRefused()
    {
        using var support = Open(new MovableClock(Now));
        var (record, folder, _) = TelemetryAgedLaunchTests.Plant(support, "dedi", Now.UtcDateTime.AddDays(-4), true);
        var nested = Path.Combine(folder, "installation-spool");
        var canary = Canary(nested);
        support.Service.ValidateSpool(nested);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        File.ReadAllText(canary).Should().Be("live");
        support.Service.Launches.All().Single(x => x.LaunchId == record.LaunchId).Copied.Should().BeFalse();
        warnings.Should().Contain(x => x.Message.Contains("holding another spool", StringComparison.Ordinal));
        TelemetryAgedLaunchTests.Deleted(warnings, record).Should().BeEmpty();
    }

    [Fact]
    public async Task ExpiredLaunchHoldingAnotherRecordsSpool_IsRefused()
    {
        using var support = Open(new MovableClock(Now));
        var (record, folder, _) = TelemetryAgedLaunchTests.Plant(support, "dedi", Now.UtcDateTime.AddDays(-4), true);
        var nested = Path.Combine(folder, "other-spool");
        var canary = Canary(nested);
        support.Service.Launches.Save(LiveRecord(nested));
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(
            support.Service,
            tracked => tracked.ProcessId == 99 ? OwnedProcessState.Matches : OwnedProcessState.Gone,
            warnings.Add,
            CancellationToken.None
        );

        File.ReadAllText(canary).Should().Be("live");
        support.Service.Launches.All().Single(x => x.LaunchId == record.LaunchId).Copied.Should().BeFalse();
        warnings.Should().Contain(x => x.Message.Contains("holding another spool", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DisjointHistoricalSpool_IsStillDeleted()
    {
        using var support = Open(new MovableClock(Now));
        var elsewhere = Path.Combine(support.Home, "elsewhere-spool");
        support.Service.ValidateSpool(elsewhere);
        var (record, folder, _) = TelemetryAgedLaunchTests.Plant(support, "dedi", Now.UtcDateTime.AddDays(-4), true);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeFalse();
        TelemetryAgedLaunchTests.Deleted(warnings, record).Should().ContainSingle();
    }

    [Fact]
    public async Task CopiedLaunchThatCannotBeDeleted_StaysPendingAndThenFinishes()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var support = Open(new MovableClock(Now));
        var (_, folder, segment) = TelemetryAgedLaunchTests.Plant(support, "dedi", Now.UtcDateTime.AddDays(-1), false);
        var warnings = new List<Exception>();

        using (new FileStream(segment, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);
        }

        Directory.GetFiles(support.Store).Should().NotBeEmpty();
        support.Service.Launches.All().Single().Copied.Should().BeFalse();
        warnings.Should().Contain(x => x.Message.StartsWith("copied but could not delete", StringComparison.Ordinal));

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeFalse();
        support.Service.Launches.All().Single().Copied.Should().BeTrue();
    }

    [Fact]
    public void Gate_DeliversEachNewMessageAndForgetsFinishedRecords()
    {
        var gate = new TelemetryDailyGate();
        var today = new DateOnly(2027, 2, 1);
        var seen = new List<Exception>();
        var copy = new InvalidOperationException("copy failed");
        var expiry = new TelemetryLaunchAgedException("could not be deleted");

        gate.Deliver("a", today, [copy], false, seen.Add);
        gate.Deliver("a", today, [copy, expiry], false, seen.Add);
        gate.Deliver("a", today, [copy, expiry], false, seen.Add);
        seen.Should().Equal(copy, expiry);

        gate.Deliver("a", today, [expiry], true, seen.Add);
        gate.Deliver("a", today, [expiry], false, seen.Add);
        seen.Should().Equal(copy, expiry, expiry, expiry);
    }

    internal static TelemetryLaunchRecord LiveRecord(string spool) =>
        new()
        {
            ServerId = "s2",
            Slot = "dedi",
            LaunchId = "live-launch",
            ProcessId = 99,
            StartedAt = Now.UtcDateTime,
            BootId = "boot",
            StartTicks = 11,
            SpoolRoot = spool
        };

    internal static string Canary(string spool)
    {
        var producer = Path.Combine(spool, "s2", "dedi", "live-launch", "run-1", "3");
        Directory.CreateDirectory(producer);
        var canary = Path.Combine(producer, "seg.open");
        File.WriteAllText(canary, "live");
        return canary;
    }
}
