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
public sealed class TelemetryCleanupStateTests : TelemetryAgedTestBase
{
    private static readonly DateTimeOffset Now = new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task UnreadableLaunchState_RefusesDeletionUntilTheNestedSpoolIsVisible()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var support = Open(new MovableClock(Now));
        var (record, folder, _) = TelemetryAgedLaunchTests.Plant(support, "dedi", Now.UtcDateTime.AddDays(-4), true);
        var nested = Path.Combine(folder, "other-spool");
        var canary = TelemetryCleanupBoundaryTests.Canary(nested);
        var other = TelemetryCleanupBoundaryTests.LiveRecord(nested);
        support.Service.Launches.Save(other);
        var warnings = new List<Exception>();

        using (new FileStream(Path.Combine(support.State, other.Id + ".json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);
        }

        File.ReadAllText(canary).Should().Be("live");
        support.Service.Launches.All().Single(x => x.LaunchId == record.LaunchId).Copied.Should().BeFalse();
        warnings.Should().Contain(x => x.Message.Contains("launch state incomplete", StringComparison.Ordinal));

        await TelemetryPendingCopy.Run(
            support.Service,
            tracked => tracked.ProcessId == other.ProcessId ? OwnedProcessState.Matches : OwnedProcessState.Gone,
            warnings.Add,
            CancellationToken.None
        );

        File.ReadAllText(canary).Should().Be("live");
        warnings.Should().Contain(x => x.Message.Contains("holding another spool", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{\"ServerId\":\"s2\",\"SpoolRo")]
    [InlineData("null")]
    public async Task UnusableLaunchRecord_RefusesDeletion(string body)
    {
        using var support = Open(new MovableClock(Now));
        var (record, folder, _) = TelemetryAgedLaunchTests.Plant(support, "dedi", Now.UtcDateTime.AddDays(-4), true);
        var canary = TelemetryCleanupBoundaryTests.Canary(Path.Combine(folder, "other-spool"));
        File.WriteAllText(Path.Combine(support.State, "broken.json"), body);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        File.ReadAllText(canary).Should().Be("live");
        support.Service.Launches.All().Single(x => x.LaunchId == record.LaunchId).Copied.Should().BeFalse();
        warnings.Should()
                .Contain(x => x.Message.Contains("launch state incomplete at " + Path.Combine(support.State, "broken.json"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task OldSpoolThatEnclosesTheCurrentSpool_DoesNotBlockCleanup()
    {
        using var support = Open(new MovableClock(Now));
        support.Service.Launches.Save(
            new TelemetryLaunchRecord
            {
                ServerId = "old",
                Slot = "dedi",
                LaunchId = "done",
                ProcessId = 7,
                StartedAt = Now.UtcDateTime.AddDays(-9),
                BootId = "boot",
                StartTicks = 1,
                SpoolRoot = support.Home + Path.DirectorySeparatorChar,
                Copied = true
            }
        );
        var (record, folder, _) = TelemetryAgedLaunchTests.Plant(support, "dedi", Now.UtcDateTime.AddDays(-1), false);
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeFalse(string.Join(" | ", warnings.Select(x => x.Message)));
        support.Service.Launches.All().Single(x => x.LaunchId == record.LaunchId).Copied.Should().BeTrue();
    }

    [Fact]
    public async Task IngestedLaunchWhoseFilesChangeBeforeCleanup_RetiresWithoutAnotherIngest()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var support = Open(new MovableClock(Now));
        var (_, folder, segment) = TelemetryAgedLaunchTests.Plant(support, "dedi", Now.UtcDateTime.AddDays(-1), false);
        var warnings = new List<Exception>();

        using (new FileStream(segment, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);
        }

        var archived = Directory.GetFiles(support.Store, "*", SearchOption.AllDirectories).Select(File.ReadAllBytes).ToList();
        support.Service.Launches.All().Single().Ingested.Should().BeTrue();
        File.WriteAllText(segment, TelemetryFixSupport.Body("changed after ingest"));

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeFalse(string.Join(" | ", warnings.Select(x => x.Message)));
        support.Service.Launches.All().Single().Copied.Should().BeTrue();
        Directory.GetFiles(support.Store, "*", SearchOption.AllDirectories).Select(File.ReadAllBytes).Should().BeEquivalentTo(archived);
    }
}
