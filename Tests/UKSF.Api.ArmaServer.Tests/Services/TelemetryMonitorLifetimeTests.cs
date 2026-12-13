using System;
using System.Diagnostics;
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
public sealed class TelemetryMonitorLifetimeTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task PendingOnly_StartupCopies()
    {
        using var support = Open(Path.Combine(Path.GetTempPath(), "mon-" + Path.GetRandomFileName()));
        var body = TelemetryFixSupport.Body("pending");
        Note(support, body, "launch1");
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(1500);

        support.ReadArchive(body).Should().Be(body);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeTrue();
    }

    [Fact]
    public async Task UnknownThenGone_AfterTrackingClears_CopiesOnce()
    {
        using var support = Open(Path.Combine(Path.GetTempPath(), "mon-" + Path.GetRandomFileName()));
        var body = TelemetryFixSupport.Body("later");
        Note(support, body, "launch1");
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "s1",
            ProcessId = 4242,
            ProcessStartedAt = TelemetryFixSupport.Started,
            HeadlessClients = [],
            Status = new GameServerStatus { Launching = true }
        };
        _servers.Add(server);
        _mockHelpers.Setup(x => x.GetGameServerExecutablePath(server)).Returns(Path.Combine(support.Home, "arma3server_x64.exe"));
        _mockProcessUtilities.Setup(x => x.FindProcessById(4242)).Returns(Process.GetCurrentProcess());
        OwnedProcesses.StartTimeReader.Value = _ => TelemetryFixSupport.Started;
        var sight = ProcessSight.Unreadable;
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(sight);
        var sawZero = false;
        _mockServersClient.Setup(x => x.ReceiveInstanceCount(It.IsAny<int>()))
                          .Callback<int>(count =>
                              {
                                  if (count == 0) sawZero = true;
                              }
                          );

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(300);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
        server.ProcessId = null;
        await Wait(() => sawZero, TimeSpan.FromSeconds(6));
        sawZero.Should().BeTrue();
        support.Archived(body).Should().BeFalse();

        sight = ProcessSight.Absent;
        await Wait(() => support.Archived(body) && support.Service.Launches.All().All(x => x.Copied), TimeSpan.FromSeconds(40));

        support.ReadArchive(body).Should().Be(body);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeTrue();
        Directory.GetFiles(support.Store).Should().ContainSingle();
        OwnedProcesses.StartTimeReader.Value = null;
    }

    [Fact]
    public async Task StoreRetryThenReceipt_WithNoTrackedServers_Copies()
    {
        var index = new RetryThenCommitIndex();
        using var support = Open(Path.Combine(Path.GetTempPath(), "retry-" + Path.GetRandomFileName()), index);
        var body = TelemetryFixSupport.Body("retry");
        Note(support, body, "launch1");
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
        index.Commit = true;
        await Wait(() => support.Archived(body) && support.Service.Launches.All().All(x => x.Copied), TimeSpan.FromSeconds(40));

        support.ReadArchive(body).Should().Be(body);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeTrue();
    }

    private static void Note(TelemetryFixSupport support, string body, string launch)
    {
        var dir = Path.Combine(support.Spool, "s1", "dedi", launch, "run-1", "7");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "seg.open"), body);
        support.Service.Launches.Save(
            new TelemetryLaunchRecord
            {
                ServerId = "s1",
                Slot = "dedi",
                LaunchId = launch,
                ProcessId = 4242,
                StartedAt = TelemetryFixSupport.Started,
                BootId = "boot-a",
                StartTicks = 10,
                SpoolRoot = support.Spool
            }
        );
    }

    private TelemetryFixSupport Open(string spool, ITelemetryIndex index = null) => new(Parts(), spool, null, index);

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

    private static async Task Wait(Func<bool> done, TimeSpan limit)
    {
        var until = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < until)
        {
            if (done()) return;
            await Task.Delay(100);
        }
    }

    private sealed class RetryThenCommitIndex : ITelemetryIndex
    {
        public bool Commit;
        private TelemetryEntry _stored;

        public Task<TelemetryEntry> Get(string runId, int producerId, int segNo) => Task.FromResult(_stored);

        public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo) =>
            Task.FromResult(
                Commit
                    ? _stored
                    : new TelemetryEntry
                    {
                        RunId = runId,
                        ProducerId = producerId,
                        SegNo = segNo,
                        Sha256 = "pending"
                    }
            );

        public Task<TelemetryInsertResult> Insert(TelemetryEntry entry)
        {
            _stored = entry;
            return Task.FromResult(new TelemetryInsertResult("inserted", entry));
        }

        public Task SaveToken(TelemetryToken token) => Task.CompletedTask;
        public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) => Task.FromResult(false);
    }
}
