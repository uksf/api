using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryCopyReadErrorTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task ReadError_KeepsTheFolder()
    {
        var spool = Path.Combine(Path.GetTempPath(), "readerr-" + Path.GetRandomFileName());
        using var support = new TelemetryFixSupport(Parts(), spool, spool);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Present, TelemetryFixSupport.Started, "boot-s1", 10);
        var body = TelemetryFixSupport.Body("locked");
        var passed = await support.Launch("s1", Path.Combine(support.Home, "arma3server_x64.exe"), body, true);
        var file = Path.Combine(TelemetryFixSupport.Producer(passed, support.LastArgs), "seg.open");
        await using var locked = OperatingSystem.IsWindows() ? new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.None);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
        Directory.Exists(TelemetryFixSupport.LaunchFolder(passed, support.LastArgs)).Should().BeTrue();
        support.Logs.Should().Contain(message => message.Contains(file, StringComparison.OrdinalIgnoreCase));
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
