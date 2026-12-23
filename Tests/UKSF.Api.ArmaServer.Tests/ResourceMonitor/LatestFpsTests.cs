using System;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ResourceMonitor;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public class LatestFpsTests
{
    [Fact]
    public async Task Running_returns_the_latest_server_and_headless_client_value()
    {
        using var runner = TestMongo.Start();
        var database = new MongoClient(runner.ConnectionString).GetDatabase($"fps-live-{ObjectId.GenerateNewId()}");
        await database.GetCollection<MissionSession>("missionSessions")
        .InsertOneAsync(
            new MissionSession
            {
                SessionId = "live",
                Mission = "Iron Wake",
                LatestServerFps = 41,
                LatestHeadlessFps = [new HeadlessClientFps { Name = "HC1", Fps = 37 }]
            }
        );
        var servers = new Mock<IGameServersContext>();
        servers.Setup(x => x.Get()).Returns([Running("live")]);

        var reading = new ResourceServerState(servers.Object, database).Running().Should().ContainSingle().Subject;

        reading.Fps.Should().Be(41);
        reading.Headless.Should().ContainSingle(client => client.Name == "HC1" && client.Fps == 37);
    }

    [Fact]
    public async Task An_old_document_with_fps_arrays_loads_and_the_monitor_does_not_read_them()
    {
        using var runner = TestMongo.Start();
        var database = new MongoClient(runner.ConnectionString).GetDatabase($"fps-old-{ObjectId.GenerateNewId()}");
        await database.GetCollection<BsonDocument>("missionSessions")
        .InsertOneAsync(
            new BsonDocument
            {
                { "sessionId", "old" },
                { "mission", "Iron Wake" },
                { "serverFps", new BsonArray { 10, 20 } },
                {
                    "headlessClientPerformance",
                    new BsonArray
                    {
                        new BsonDocument
                        {
                            { "name", "HC1" }, { "fps", new BsonArray { 30, 31 } }
                        }
                    }
                },
                {
                    "playerPerformance",
                    new BsonArray
                    {
                        new BsonDocument
                        {
                            { "uid", "p" }, { "fps", new BsonArray { 40 } }
                        }
                    }
                }
            }
        );
        var loaded = await database.GetCollection<MissionSession>("missionSessions").Find(session => session.SessionId == "old").SingleAsync();
        loaded.SessionId.Should().Be("old");
        loaded.LatestServerFps.Should().BeNull();
        loaded.LatestHeadlessFps.Should().BeEmpty();
        var servers = new Mock<IGameServersContext>();
        servers.Setup(x => x.Get()).Returns([Running("old")]);

        var reading = new ResourceServerState(servers.Object, database).Running().Should().ContainSingle().Subject;

        reading.Fps.Should().BeNull();
        reading.Headless.Should().BeEmpty();
    }

    private static DomainGameServer Running(string sessionId) =>
        new()
        {
            Id = "srv",
            Name = "Main",
            Status = new GameServerStatus
            {
                Running = true,
                AiCount = 3,
                CurrentMissionSessionId = sessionId
            }
        };
}
