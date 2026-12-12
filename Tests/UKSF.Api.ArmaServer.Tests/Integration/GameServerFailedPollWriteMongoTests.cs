using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerFailedPollWriteMongoTests : GameServerMongoHarness
{
    [Fact]
    public async Task TimedOutPoll_IssuesZeroMongoUpdateCommands()
    {
        var process = Process.GetCurrentProcess();
        var started = OwnedProcesses.StartTimeOf(process)!.Value;
        var live = new TrackedProcess(process.Id, started);
        var dead = new TrackedProcess(424242, started);
        var context = new CountingServers(Database);
        var server = new DomainGameServer
        {
            Name = "Alpha",
            ApiPort = 2511,
            ProcessId = process.Id,
            ProcessStartedAt = started,
            HeadlessClients = [live, dead],
            Status = new GameServerStatus
            {
                Running = false,
                Launching = true,
                Players = ["Ada"],
                Map = "Stratis"
            }
        };
        await context.Add(server);
        await Database.RunCommandAsync<BsonDocument>(new BsonDocument("profile", 2));
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        var http = new Mock<IHttpClientFactory>();
        http.Setup(x => x.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(new PollHandler(_ => throw new TaskCanceledException()), disposeHandler: false));
        var manager = CreateManager(context, processes.Object, http.Object, skipStatusPoll: false);

        await manager.GetAllServerStatusesAsync();

        context.UpdateCommands.Should().Be(0);
        var profile = Database.GetCollection<BsonDocument>("system.profile");
        var updates = await profile.Find(Builders<BsonDocument>.Filter.Eq("op", "update")).ToListAsync();
        updates.Should().BeEmpty();
        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.HeadlessClients.Should().Equal(live, dead);
        stored.Status.Running.Should().BeFalse();
        stored.Status.Players.Should().Equal("Ada");
    }

    private sealed class CountingServers : GameServersContext
    {
        public int UpdateCommands { get; private set; }

        public CountingServers(IMongoDatabase database) : base(new MongoCollectionFactory(database), Mock.Of<IEventBus>()) { }

        public override Task Update(string id, UpdateDefinition<DomainGameServer> update)
        {
            UpdateCommands++;
            return base.Update(id, update);
        }
    }
}
