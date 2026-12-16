using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerLifecycleWriteMongoTests : GameServerMongoHarness
{
    private static readonly TrackedProcess Spawned = new(6001, new DateTime(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc), "boot-a", 600);

    private async Task<(RenameAfterRead Context, DomainGameServer Server)> Seed(DomainGameServer server)
    {
        var context = new RenameAfterRead(Database, Stored);
        server.Name = "Alpha";
        await context.Add(server);
        return (context, server);
    }

    private Task<DomainGameServer> StoredRow(string id) => Stored.Find(x => x.Id == id).SingleAsync();

    [Fact]
    public async Task Launch_KeepsARenameWrittenAfterItsRead()
    {
        var (context, server) = await Seed(new DomainGameServer { ApiPort = 2501, Status = new GameServerStatus() });
        TestProcess.Sight(Spawned);
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.LaunchManagedProcess(
                            It.IsAny<string>(),
                            It.IsAny<string>(),
                            It.IsAny<ProcessPriorityClass>(),
                            It.IsAny<IReadOnlyDictionary<string, string>>()
                        )
                 )
                 .Returns(Spawned.ProcessId);
        using var temp = new TempDirectory("uksf-lifecycle");
        var config = temp.Combine("lifecycle.cfg");
        var manager = CreateManager(
            context,
            processes.Object,
            Mock.Of<IHttpClientFactory>(),
            skipStatusPoll: true,
            helpers =>
            {
                helpers.Setup(x => x.GetGameServerConfigPath(It.IsAny<DomainGameServer>())).Returns(config);
                helpers.Setup(x => x.GetGameServerExecutablePath(It.IsAny<DomainGameServer>())).Returns("arma3server_x64");
                helpers.Setup(x => x.FormatGameServerLaunchArguments(It.IsAny<DomainGameServer>())).Returns("-port=2302");
            }
        );

        await manager.LaunchServerAsync(new DomainGameServer { Id = server.Id, Name = "stale" }, null, "tester", 1);

        var stored = await StoredRow(server.Id);
        stored.Name.Should().Be("Renamed");
        stored.ProcessId.Should().Be(Spawned.ProcessId);
        stored.ProcessStartTicks.Should().Be(Spawned.StartTicks);
        stored.Status.Launching.Should().BeTrue();
    }

    [Fact]
    public async Task StopPhaseEvent_KeepsARenameWrittenAfterItsRead()
    {
        var (context, server) = await Seed(
            new DomainGameServer
            {
                ApiPort = 2502,
                ProcessId = 2502,
                Status = new GameServerStatus { Running = true, StopPhase = StopPhase.Ending }
            }
        );
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        await manager.HandleStopSavingAsync(2502);

        var stored = await StoredRow(server.Id);
        stored.Name.Should().Be("Renamed");
        stored.Status.StopPhase.Should().Be(StopPhase.Saving);
    }

    [Fact]
    public async Task ResetOfAnExitedServer_KeepsARenameWrittenAfterItsRead()
    {
        var server = new DomainGameServer { ApiPort = 2503, Status = new GameServerStatus { Running = true } };
        TestProcess.Assign(server, Spawned);
        var (context, _) = await Seed(server);
        TestProcess.Sight();
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        manager.EnsureMonitorRunning();
        var stored = await StoredRow(server.Id);
        for (var waited = 0; stored.ProcessId is not null && waited < 100; waited++)
        {
            await Task.Delay(100);
            stored = await StoredRow(server.Id);
        }

        stored.Name.Should().Be("Renamed");
        stored.ProcessId.Should().BeNull();
        stored.Status.Running.Should().BeFalse();
    }

    [Fact]
    public async Task MissionSession_KeepsARenameWrittenAfterItsRead()
    {
        var (context, server) = await Seed(new DomainGameServer { ApiPort = 2504, Status = new GameServerStatus { Running = true } });
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        (await manager.RecordMissionSessionAsync(2504, "session-1", true, null, () => Task.CompletedTask)).Should().BeTrue();

        var stored = await StoredRow(server.Id);
        stored.Name.Should().Be("Renamed");
        stored.Status.CurrentMissionSessionId.Should().Be("session-1");
    }

    [Fact]
    public async Task Heartbeat_KeepsAnEditOfUnobservedFieldsWrittenAfterItsFirstRead()
    {
        var (context, server) = await Seed(
            new DomainGameServer
            {
                ApiPort = 2505,
                ProcessId = 1,
                Status = new GameServerStatus
                {
                    Running = true,
                    Players = ["Ada"],
                    CurrentMissionSessionId = "session-kept"
                }
            }
        );
        context.Competing = Builders<DomainGameServer>.Update.Set(x => x.Name, "Renamed").Set(x => x.Status.CurrentMissionSessionId, "session-edited");
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        await manager.HandleServerStatusAsync(2505, new Dictionary<string, object> { ["map"] = "Altis", ["players"] = new List<object> { "Ada" } });

        var stored = await StoredRow(server.Id);
        stored.Name.Should().Be("Renamed");
        stored.Status.CurrentMissionSessionId.Should().Be("session-edited");
        stored.Status.Map.Should().Be("Altis");
    }

    [Fact]
    public async Task Heartbeat_PublishesARenameWrittenAfterItsReadWithTheNewStatus()
    {
        var published = await PublishHeartbeatAfterCompetingEdit(2506, Builders<DomainGameServer>.Update.Set(x => x.Name, "Renamed"));

        published.Name.Should().Be("Renamed");
        published.Status.Map.Should().Be("Altis");
        published.Status.Players.Should().Equal("Ada", "Bea");
    }

    [Fact]
    public async Task Heartbeat_PublishesAConfigEditWrittenAfterItsReadWithTheNewStatus()
    {
        var published = await PublishHeartbeatAfterCompetingEdit(
            2507,
            Builders<DomainGameServer>.Update.Set(x => x.Port, 2399).Set(x => x.NumberHeadlessClients, 3).Set(x => x.Password, "edited")
        );

        published.Port.Should().Be(2399);
        published.NumberHeadlessClients.Should().Be(3);
        published.Password.Should().Be("edited");
        published.Status.Map.Should().Be("Altis");
        published.Status.Players.Should().Equal("Ada", "Bea");
    }

    [Fact]
    public async Task Edit_WhileAHeartbeatWaits_PublishesTheEditBeforeTheHeartbeatPublishesTheEditedRow()
    {
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Alpha",
            ApiPort = 2508,
            ProcessId = 1,
            Status = new GameServerStatus { Running = true }
        };
        await context.Add(server);
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);
        Task heartbeat = null;

        await manager.EditAndPublishAsync(
            server.Id,
            async () =>
            {
                heartbeat = Task.Run(() => manager.HandleServerStatusAsync(2508, new Dictionary<string, object> { ["map"] = "Altis" }));
                await Stored.UpdateOneAsync(x => x.Id == server.Id, Builders<DomainGameServer>.Update.Set(x => x.Name, "Renamed"));
                return false;
            }
        );
        await heartbeat;

        Published.Select(update => (update.Server.Name, update.Server.Status.Map)).Should().Equal(("Renamed", null), ("Renamed", "Altis"));
    }

    private async Task<DomainGameServer> PublishHeartbeatAfterCompetingEdit(int apiPort, UpdateDefinition<DomainGameServer> edit)
    {
        var (context, _) = await Seed(
            new DomainGameServer
            {
                ApiPort = apiPort,
                Port = 2302,
                ProcessId = 1,
                Status = new GameServerStatus { Running = true, Players = ["Ada"] }
            }
        );
        context.Competing = edit;
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        await manager.HandleServerStatusAsync(apiPort, new Dictionary<string, object> { ["map"] = "Altis", ["players"] = new List<object> { "Ada", "Bea" } });

        Published.Should().ContainSingle();
        return Published[0].Server;
    }

    private sealed class RenameAfterRead(IMongoDatabase database, MongoDB.Driver.IMongoCollection<DomainGameServer> stored)
        : GameServersContext(new MongoCollectionFactory(database), Mock.Of<IEventBus>())
    {
        private bool _edited;

        public UpdateDefinition<DomainGameServer> Competing { get; set; } = Builders<DomainGameServer>.Update.Set(x => x.Name, "Renamed");

        public override DomainGameServer GetSingle(string id)
        {
            var server = base.GetSingle(id);
            if (server is not null && !_edited)
            {
                _edited = true;
                stored.UpdateOne(x => x.Id == server.Id, Competing);
            }

            return server;
        }
    }
}
