using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryCopyBoundaryTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task MissingLaunchFolder_IsCopiedAndLogged()
    {
        var spool = Path.Combine(Path.GetTempPath(), "miss-" + Path.GetRandomFileName());
        using var support = Open(spool, spool);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        var passed = await support.Launch("s1", Path.Combine(support.Home, "arma3server_x64.exe"), TelemetryFixSupport.Body("missing"), false);
        var folder = TelemetryFixSupport.LaunchFolder(passed, support.LastArgs);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeTrue();
        support.Logs.Should()
               .Contain(message => message.Contains("missing", StringComparison.OrdinalIgnoreCase) &&
                                   message.Contains(folder, StringComparison.OrdinalIgnoreCase)
               );
    }

    [Fact]
    public async Task Retry_LogsTheFileAndKeepsTheFolder() => await OutcomeKeepsFolder(new FixedOutcomeIndex("retry"), "retry");

    [Fact]
    public async Task Conflict_LogsTheFileAndKeepsTheFolder() => await OutcomeKeepsFolder(new FixedOutcomeIndex("conflict"), "conflict");

    [Fact]
    public async Task Copied_DeletesTheLaunchFolder()
    {
        var spool = Path.Combine(Path.GetTempPath(), "del-" + Path.GetRandomFileName());
        using var support = Open(spool, spool);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        var body = TelemetryFixSupport.Body("delete");
        var passed = await support.Launch("s1", Path.Combine(support.Home, "arma3server_x64.exe"), body, true);
        var folder = TelemetryFixSupport.LaunchFolder(passed, support.LastArgs);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        support.ReadArchive(body).Should().Be(body);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeTrue();
        Directory.Exists(folder).Should().BeFalse();
    }

    private async Task OutcomeKeepsFolder(ITelemetryIndex index, string outcome)
    {
        var spool = Path.Combine(Path.GetTempPath(), outcome + "-" + Path.GetRandomFileName());
        using var support = Open(spool, spool, index);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        var body = TelemetryFixSupport.Body(outcome);
        var passed = await support.Launch("s1", Path.Combine(support.Home, "arma3server_x64.exe"), body, true);
        var file = Segment(passed, support.LastArgs);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
        Directory.Exists(TelemetryFixSupport.LaunchFolder(passed, support.LastArgs)).Should().BeTrue();
        File.Exists(file).Should().BeTrue();
        support.Logs.Should()
               .Contain(message => message.Contains(outcome, StringComparison.OrdinalIgnoreCase) && message.Contains(file, StringComparison.OrdinalIgnoreCase));
    }

    private static string Segment(string root, string args) => Path.Combine(TelemetryFixSupport.Producer(root, args), "seg.open");

    private TelemetryFixSupport Open(string config, string env, ITelemetryIndex index = null) => new(Parts(), config, env, index);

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

    private sealed class FixedOutcomeIndex(string outcome) : ITelemetryIndex
    {
        public Task<TelemetryEntry> Get(string runId, int producerId, int segNo) =>
            Task.FromResult(
                outcome == "conflict"
                    ? new TelemetryEntry
                    {
                        RunId = runId,
                        ProducerId = producerId,
                        SegNo = segNo,
                        Sha256 = "other"
                    }
                    : null
            );

        public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo) =>
            Task.FromResult(
                outcome == "retry"
                    ? new TelemetryEntry
                    {
                        RunId = runId,
                        ProducerId = producerId,
                        SegNo = segNo,
                        Sha256 = "pending"
                    }
                    : null
            );

        public Task<TelemetryInsertResult> Insert(TelemetryEntry entry) => Task.FromResult(new TelemetryInsertResult("inserted", entry));
        public Task SaveToken(TelemetryToken token) => Task.CompletedTask;
        public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) => Task.FromResult(false);
    }
}
