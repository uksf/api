using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ScheduledActions;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;
using UKSF.Api.ArmaServer.Tests;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerNightlyLeftoverMongoTests : GameServerMongoHarness
{
    private readonly List<RecordedRequest> _requests = [];
    private readonly PollHandler _handler;

    public GameServerNightlyLeftoverMongoTests()
    {
        _handler = new PollHandler(async request =>
            {
                _requests.Add(new RecordedRequest(request.RequestUri?.ToString(), request.Content is null ? "" : await request.Content.ReadAsStringAsync()));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[[\"players\",[]],[\"checksIdleShutdown\",true]]") };
            }
        );
    }

    [Fact]
    public async Task Cleanup_WarnsAndDoesNotKillALaunchThatNeverLoadedAMissionAfterThirtyMinutes()
    {
        var process = Process.GetCurrentProcess();
        var started = TestProcess.StartedAt(process)!.Value;
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "StuckLaunch",
            ApiPort = 2307,
            ProcessId = process.Id,
            ProcessStartedAt = started,
            Status = new GameServerStatus { Launching = true, Running = false }
        };
        await context.Add(server);
        var processes = Owned(process);
        var logger = new Mock<IUksfLogger>();
        var manager = CreateManager(context, processes.Object, Http(), skipStatusPoll: true);
        var clock = new Mock<IClock>();
        clock.Setup(x => x.UtcNow()).Returns(started.AddMinutes(31));

        await Cleanup(manager, context, clock.Object, logger.Object).Run();

        logger.Verify(x => x.LogWarning(It.Is<string>(message => message.Contains("StuckLaunch") && message.Contains("Launching"))), Times.Once);
        processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
        _requests.Should().BeEmpty();
        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.ProcessId.Should().Be(process.Id);
        stored.Status.Launching.Should().BeTrue();
        stored.Status.Running.Should().BeFalse();
    }

    [Fact]
    public async Task Cleanup_WarnsWhenSavingIsOlderThanThirtyMinutesAndStillStopsAnIdleServer()
    {
        var process = Process.GetCurrentProcess();
        var now = new DateTime(2026, 8, 1, 2, 0, 0, DateTimeKind.Utc);
        var context = CreateContext();
        var stalled = new DomainGameServer
        {
            Name = "Stalled",
            ApiPort = 2308,
            ProcessId = 9090,
            Status = new GameServerStatus
            {
                Running = true,
                Players = [],
                CurrentMissionSessionId = "mission-stalled",
                StopPhase = StopPhase.Saving,
                StopPhaseEnteredAt = now.AddMinutes(-31)
            }
        };
        var idle = new DomainGameServer
        {
            Name = "Idle",
            ApiPort = 2309,
            ProcessId = process.Id,
            ProcessStartedAt = TestProcess.StartedAt(process),
            Status = new GameServerStatus
            {
                Running = true,
                Players = [],
                CurrentMissionSessionId = "mission-idle"
            }
        };
        await context.Add(stalled);
        await context.Add(idle);
        var processes = Owned(process);
        var logger = new Mock<IUksfLogger>();
        var clock = new Mock<IClock>();
        clock.Setup(x => x.UtcNow()).Returns(now);
        var manager = CreateManager(context, processes.Object, Http(), skipStatusPoll: false);

        await Cleanup(manager, context, clock.Object, logger.Object).Run();

        logger.Verify(x => x.LogWarning(It.Is<string>(message => message.Contains("Stalled") && message.Contains("Saving"))), Times.Once);
        processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
        var shutdown = _requests.Single(request => request.Url == "http://127.0.0.1:2309/command");
        shutdown.Body.Should().Be("[\"shutdown\",\"idle\"]");
        var storedStalled = await Stored.Find(x => x.Id == stalled.Id).SingleAsync();
        storedStalled.ProcessId.Should().Be(9090);
        storedStalled.Status.StopPhase.Should().Be(StopPhase.Saving);
        var storedIdle = await Stored.Find(x => x.Id == idle.Id).SingleAsync();
        storedIdle.ProcessId.Should().Be(process.Id);
        storedIdle.Status.StopPhase.Should().Be(StopPhase.Ending);
    }

    private IHttpClientFactory Http()
    {
        var http = new Mock<IHttpClientFactory>();
        http.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_handler, disposeHandler: false));
        return http.Object;
    }

    private static Mock<IProcessUtilities> Owned(Process process)
    {
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        return processes;
    }

    private static ActionCleanupRunningServers Cleanup(GameServerProcessManager manager, IGameServersContext context, IClock clock, IUksfLogger logger)
    {
        return new ActionCleanupRunningServers(Mock.Of<ISchedulerService>(), Mock.Of<IVariablesService>(), clock, logger, manager, context);
    }

    private sealed record RecordedRequest(string Url, string Body);
}
