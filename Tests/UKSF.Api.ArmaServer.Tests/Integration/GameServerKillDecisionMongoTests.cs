using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Processes;
using Xunit;
using UKSF.Api.ArmaServer.Tests;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerKillDecisionMongoTests : GameServerMongoHarness
{
    [Fact]
    public async Task Stop_UsesTheMongoRowNotAnEarlierCachedRow()
    {
        var process = Process.GetCurrentProcess();
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Live",
            ApiPort = 2303,
            ProcessId = process.Id,
            ProcessStartedAt = TestProcess.StartedAt(process),
            Status = new GameServerStatus { Running = false }
        };
        await context.Add(server);
        await Stored.UpdateOneAsync(
            x => x.Id == server.Id,
            Builders<DomainGameServer>.Update.Set(x => x.Status.Running, true).Set(x => x.Status.CurrentMissionSessionId, "mission-live")
        );
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        var manager = CreateManager(context, processes.Object, Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        await manager.StopServerAsync(server);

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.Status.StopPhase.Should().Be(StopPhase.Ending);
        stored.ProcessId.Should().Be(process.Id);
    }

    [Fact]
    public async Task Cleanup_DoesNotKillAServerWhoseMongoRowHasPlayers()
    {
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Night",
            ProcessId = 4242,
            Status = new GameServerStatus { Running = true, Players = [] }
        };
        await context.Add(server);
        await Stored.UpdateOneAsync(x => x.Id == server.Id, Builders<DomainGameServer>.Update.Set(x => x.Status.Players, new List<string> { "Ada" }));
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);
        var cleanup = CreateCleanup(manager, context);

        await cleanup.Run();

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.ProcessId.Should().Be(4242);
        stored.Status.Players.Should().Equal("Ada");
    }

    [Fact]
    public async Task Cleanup_StopsAnEmptyMissionLoadedServerAndKeepsItsProcess()
    {
        var process = Process.GetCurrentProcess();
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Night",
            ApiPort = 2303,
            ProcessId = process.Id,
            ProcessStartedAt = TestProcess.StartedAt(process),
            Status = new GameServerStatus
            {
                Running = true,
                Players = [],
                CurrentMissionSessionId = "mission-night"
            }
        };
        await context.Add(server);
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        var http = new Mock<IHttpClientFactory>();
        http.Setup(x => x.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(
                         new PollHandler(_ => Task.FromResult(
                                             new HttpResponseMessage(HttpStatusCode.OK)
                                             {
                                                 Content = new StringContent("[[\"players\",[]],[\"checksIdleShutdown\",true]]")
                                             }
                                         )
                         ),
                         disposeHandler: false
                     )
            );
        var manager = CreateManager(context, processes.Object, http.Object, skipStatusPoll: false);
        var cleanup = CreateCleanup(manager, context);

        await cleanup.Run();
        var pending = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        pending.Status.StopPhase.Should().Be(StopPhase.None);
        await manager.AdvanceStopPhaseAsync(server.ApiPort, StopPhase.Ending, "shutdown_ending");

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.Status.StopPhase.Should().Be(StopPhase.Ending);
        stored.ProcessId.Should().Be(process.Id);
    }

    [Fact]
    public async Task Stop_KeepsARenameWrittenAfterTheRowIsRead()
    {
        var context = new RenameAfterStopRead(Database, Stored);
        var server = new DomainGameServer
        {
            Name = "Live",
            ApiPort = 2303,
            Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "mission-live" }
        };
        await context.Add(server);
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        await manager.StopServerAsync(server);

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.Name.Should().Be("Renamed");
        stored.Status.StopPhase.Should().Be(StopPhase.Ending);
    }

    [Fact]
    public async Task Kill_KeepsARenameWrittenAfterTheRowIsRead()
    {
        var context = new RenameAfterStopRead(Database, Stored);
        var server = new DomainGameServer
        {
            Name = "Live",
            ApiPort = 2304,
            ProcessId = 4242,
            ProcessStartedAt = new DateTime(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc),
            Status = new GameServerStatus { Running = true }
        };
        await context.Add(server);
        TestProcess.Sight();
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        await manager.KillServerAsync(server);

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.Name.Should().Be("Renamed");
        stored.ProcessId.Should().BeNull();
        stored.Status.Running.Should().BeFalse();
    }

    private sealed class RenameAfterStopRead : GameServersContext
    {
        private const int ReadThatFeedsTheStopWrite = 1;
        private readonly MongoDB.Driver.IMongoCollection<DomainGameServer> _stored;
        private int _reads;

        public RenameAfterStopRead(IMongoDatabase database, MongoDB.Driver.IMongoCollection<DomainGameServer> stored) : base(
            new MongoCollectionFactory(database),
            Mock.Of<IEventBus>()
        )
        {
            _stored = stored;
        }

        public override DomainGameServer GetSingle(string id)
        {
            var server = base.GetSingle(id);
            if (++_reads == ReadThatFeedsTheStopWrite && server is not null)
            {
                _stored.UpdateOne(x => x.Id == server.Id, Builders<DomainGameServer>.Update.Set(x => x.Name, "Renamed"));
            }

            return server;
        }
    }
}
