using System;
using System.Diagnostics;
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

public sealed class GameServerNightlyStuckWarningMongoTests : GameServerMongoHarness
{
    [Fact]
    public async Task OldStuckLaunch_IsWarnedAndNotKilled()
    {
        var process = Process.GetCurrentProcess();
        var started = TestProcess.StartedAt(process)!.Value;
        var context = CreateContext();
        var server = await Add(context, "StuckLaunch", 2331, process, new GameServerStatus { Launching = true, Running = false }, started);
        var processes = Owned(process);
        var logger = new Mock<IUksfLogger>();
        var clock = new Mock<IClock>();
        clock.Setup(x => x.UtcNow()).Returns(started.AddMinutes(31));

        await Cleanup(context, processes.Object, clock.Object, logger.Object).Run();

        logger.Verify(x => x.LogWarning(It.Is<string>(message => message.Contains("StuckLaunch") && message.Contains("Launching"))), Times.Once);
        processes.Verify(x => x.KillProcess(It.IsAny<Process>(), It.IsAny<bool>()), Times.Never);
        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.ProcessId.Should().Be(process.Id);
        stored.Status.Launching.Should().BeTrue();
        stored.Status.Running.Should().BeFalse();
    }

    [Fact]
    public async Task OverdueSaving_WithOwnedLaunchAndNoSession_IsWarnedAndNotKilled()
    {
        var process = Process.GetCurrentProcess();
        var started = TestProcess.StartedAt(process)!.Value;
        var now = started.AddMinutes(31);
        var context = CreateContext();
        var server = await Add(
            context,
            "StalledSave",
            2332,
            process,
            new GameServerStatus
            {
                Launching = true,
                Running = false,
                StopPhase = StopPhase.Saving,
                StopPhaseEnteredAt = now.AddMinutes(-31)
            },
            started
        );
        var processes = Owned(process);
        var logger = new Mock<IUksfLogger>();
        var clock = new Mock<IClock>();
        clock.Setup(x => x.UtcNow()).Returns(now);

        await Cleanup(context, processes.Object, clock.Object, logger.Object).Run();

        logger.Verify(x => x.LogWarning(It.Is<string>(message => message.Contains("StalledSave") && message.Contains("Saving"))), Times.Once);
        processes.Verify(x => x.KillProcess(It.IsAny<Process>(), It.IsAny<bool>()), Times.Never);
        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.ProcessId.Should().Be(process.Id);
        stored.Status.Launching.Should().BeTrue();
        stored.Status.Running.Should().BeFalse();
        stored.Status.StopPhase.Should().Be(StopPhase.Saving);
        stored.Status.CurrentMissionSessionId.Should().BeNull();
    }

    private GameServerProcessManager Manager(GameServersContext context, IProcessUtilities processes) =>
        CreateManager(context, processes, Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

    private ActionCleanupRunningServers Cleanup(GameServersContext context, IProcessUtilities processes, IClock clock, IUksfLogger logger)
    {
        return new ActionCleanupRunningServers(Mock.Of<ISchedulerService>(), Mock.Of<IVariablesService>(), clock, logger, Manager(context, processes), context);
    }

    private static Mock<IProcessUtilities> Owned(Process process)
    {
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        return processes;
    }

    private static async Task<DomainGameServer> Add(
        GameServersContext context,
        string name,
        int port,
        Process process,
        GameServerStatus status,
        DateTime started
    )
    {
        var server = new DomainGameServer
        {
            Name = name,
            ApiPort = port,
            ProcessId = process.Id,
            ProcessStartedAt = started,
            Status = status
        };
        await context.Add(server);
        return server;
    }
}
