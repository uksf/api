using System;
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
public sealed class TelemetryCopyClockTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task PendingCopyFixture_PinsLaunchAgeUnderThirtyDays()
    {
        var spool = Path.Combine(Path.GetTempPath(), "copy-clock-" + Path.GetRandomFileName());
        using var support = new TelemetryFixSupport(Parts(), spool, spool);
        var pinned = new DateTimeOffset(TelemetryFixSupport.Started.AddDays(1), TimeSpan.Zero);
        var folder = Path.Combine(spool, "v3", "s1", "dedi", "launch1");
        var producer = Path.Combine(folder, "run-1", "7");
        Directory.CreateDirectory(producer);
        File.WriteAllText(Path.Combine(producer, "seg.open"), TelemetryFixSupport.Body("clock"));
        File.WriteAllText(Path.Combine(producer, "unexpected"), "keep");
        support.Service.Launches.Save(
            new TelemetryLaunchRecord
            {
                ServerId = "s1",
                Slot = "dedi",
                LaunchId = "launch1",
                ProcessId = 42,
                StartedAt = TelemetryFixSupport.Started,
                BootId = "boot",
                StartTicks = 10,
                SpoolRoot = support.Spool
            }
        );

        await TelemetryPendingCopy.Run(support.Service, _ => OwnedProcessState.Gone, _ => { }, CancellationToken.None);

        Directory.Exists(folder).Should().BeTrue();
        support.Service.Launches.All().Single().Copied.Should().BeFalse();
        support.Service.Clock.GetUtcNow().Should().Be(pinned);
        (support.Service.Clock.GetUtcNow().UtcDateTime - TelemetryFixSupport.Started).Should().BeLessThan(TimeSpan.FromDays(30));
        support.Service.Clock.Should().NotBeSameAs(TimeProvider.System);
    }

    private TelemetryFixParts Parts() =>
        new()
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
        };
}
