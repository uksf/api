using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MassTransit;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.ArmaServer.Npc.Services;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class PersistenceSlotGuardMongoTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 10, 9, 18, 14, 21, 108, DateTimeKind.Utc);
    private const string Key = "Altis_op_iron_anvil";
    private const string SaveId = "00000000000000ab19f3c2e1a0b4d8e70000000000000001";
    private const int Home = 2302;
    private const int Other = 2303;

    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly IMongoDatabase _database;
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly GameServerEventsController _controller;

    public PersistenceSlotGuardMongoTests()
    {
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"persistence-slot-{ObjectId.GenerateNewId()}");
        _controller = ControllerFor(_database);
    }

    private GameServerEventsController ControllerFor(IMongoDatabase database)
    {
        var service = new PersistenceSessionsService(new PersistenceSessionsContext(new MongoCollectionFactory(database), database), _logger.Object);
        var handler = new GameServerEventHandler(
            Mock.Of<IGameServerProcessManager>(),
            Mock.Of<IGameServersContext>(),
            Mock.Of<IPublishEndpoint>(),
            Mock.Of<IMissionStatsService>(),
            Mock.Of<IPerformanceService>(),
            service,
            _logger.Object,
            Mock.Of<INpcBrokerService>(),
            Mock.Of<IMissionSessionCaptureService>()
        );
        return new GameServerEventsController(handler, Mock.Of<IServiceScopeFactory>(), _logger.Object);
    }

    public void Dispose() => _runner.Dispose();

    [Theory]
    [InlineData("2")]
    [InlineData("3")]
    public async Task ForeignPortWithinTenMinutes_IsRefusedWith409_AndKeepsTheStoredSave(string protocol)
    {
        var first = await Post(protocol, "crate_ammo_home", T0, Home);
        var refused = await Post(protocol, "crate_ammo_other", T0.AddMinutes(1), Other);

        Status(first).Should().Be(200);
        refused.Should().BeOfType<ConflictResult>();
        Stored().DeletedObjects.Should().Equal("crate_ammo_home");
        _logger.Verify(x => x.LogWarning(It.Is<string>(message => message.Contains(Key) && message.Contains("2302") && message.Contains("2303"))), Times.Once);
        _logger.Verify(x => x.LogError(It.IsAny<string>(), It.IsAny<Exception>()), Times.Never);
    }

    [Theory]
    [InlineData("2", false, false, 200)]
    [InlineData("3", false, false, 200)]
    [InlineData("2", true, false, 409)]
    [InlineData("3", false, true, 409)]
    public async Task ForeignPortDependsOnStoredServerStatus(string protocol, bool running, bool launching, int expected)
    {
        await _database.GetCollection<DomainGameServer>("gameServers")
                       .InsertOneAsync(new DomainGameServer { ApiPort = Home, Status = new GameServerStatus { Running = running, Launching = launching } });
        await Post(protocol, "crate_ammo_home", T0, Home);

        var result = await Post(protocol, "crate_ammo_other", T0.AddMinutes(1), Other);

        Status(result).Should().Be(expected);
        Stored().DeletedObjects.Should().Equal(expected == 200 ? "crate_ammo_other" : "crate_ammo_home");
    }

    [Theory]
    [InlineData("2")]
    [InlineData("3")]
    public async Task PortZeroAfterRealPortWithinTenMinutes_IsRefusedWith409_AndKeepsTheStoredSave(string protocol)
    {
        var first = await Post(protocol, "crate_ammo_home", T0, Home);
        var refused = await Post(protocol, "crate_ammo_zero", T0.AddMinutes(1), 0);

        Status(first).Should().Be(200);
        refused.Should().BeOfType<ConflictResult>();
        Stored().DeletedObjects.Should().Equal("crate_ammo_home");
        Stored().ServerPort.Should().Be(Home);
        _logger.Verify(
            x => x.LogWarning(It.Is<string>(message => message.Contains(Key) && message.Contains("stored port 2302") && message.Contains("request port 0"))),
            Times.Once
        );
        _logger.Verify(x => x.LogError(It.IsAny<string>(), It.IsAny<Exception>()), Times.Never);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("3")]
    public async Task ForeignPortAfterTenMinutes_IsAllowed(string protocol)
    {
        await Post(protocol, "crate_ammo_home", T0, Home);
        await _database.GetCollection<DomainPersistenceSession>("persistenceSessions")
                       .UpdateOneAsync(x => x.Key == Key, Builders<DomainPersistenceSession>.Update.Set(x => x.SavedAt, DateTime.UtcNow.AddMinutes(-11)));

        var later = await Post(protocol, "crate_ammo_later", T0.AddMinutes(12), Other);

        Status(later).Should().Be(200);
        Stored().DeletedObjects.Should().Equal("crate_ammo_later");
    }

    [Theory]
    [InlineData("2")]
    [InlineData("3")]
    public async Task SamePortWithinTenMinutes_IsAllowed(string protocol)
    {
        await Post(protocol, "crate_ammo_home", T0, Home);

        var again = await Post(protocol, "crate_ammo_again", T0.AddMinutes(1), Home);

        Status(again).Should().Be(200);
        Stored().DeletedObjects.Should().Equal("crate_ammo_again");
    }

    [Theory]
    [InlineData("2")]
    [InlineData("3")]
    public async Task ConcurrentPorts_SecondWriteAfterFirstCommit_KeepsTheWinnerAndRefusesTheLoser(string protocol)
    {
        await _database.GetCollection<DomainPersistenceSession>("persistenceSessions")
                       .InsertOneAsync(
                           new DomainPersistenceSession
                           {
                               Key = Key,
                               DeletedObjects = ["crate_ammo_expired"],
                               SavedAt = DateTime.UtcNow.AddMinutes(-11),
                               SaveEnqueuedAt = T0,
                               ServerPort = Home
                           }
                       );
        var gate = new PersistenceWriteGate();
        var controller = ControllerFor(gate.Wrap(_database));

        gate.Slot = 1;
        var home = Post(protocol, "crate_ammo_home", T0.AddMinutes(12), Home, controller);
        gate.Slot = 2;
        var other = Post(protocol, "crate_ammo_other", T0.AddMinutes(13), Other, controller);
        var winner = await home;
        gate.ReleaseSecond();
        var loser = await other;

        Status(winner).Should().Be(200);
        loser.Should().BeOfType<ConflictResult>();
        Stored().DeletedObjects.Should().Equal("crate_ammo_home");
        _logger.Verify(x => x.LogWarning(It.Is<string>(message => message.Contains(Key) && message.Contains("2302") && message.Contains("2303"))), Times.Once);
        _logger.Verify(x => x.LogError(It.IsAny<string>(), It.IsAny<Exception>()), Times.Never);
    }

    private async Task<IActionResult> Post(string protocol, string marker, DateTime enqueuedAt, int port, GameServerEventsController controller = null)
    {
        var body = Body(marker);
        var bytes = Encoding.UTF8.GetBytes(body);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Body = new System.IO.MemoryStream(bytes);
        httpContext.Request.Headers["X-Api-Port"] = port.ToString();
        httpContext.Request.Headers["X-Uksf-Protocol"] = protocol;
        httpContext.Request.Headers["X-Enqueued-At"] = enqueuedAt.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        if (protocol == "3")
        {
            httpContext.Request.Headers["X-Save-Id"] = SaveId + port + marker.Length;
            httpContext.Request.Headers["X-Save-Sha256"] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }

        var target = controller ?? _controller;
        target.ControllerContext = new ControllerContext { HttpContext = httpContext };
        return await target.ReceiveEvent();
    }

    private static string Body(string marker) =>
        $"""["persistence_save",[["key","{Key}"],["sessionId","sess-iron-anvil"],["data",[["objects",[]],["players",[]],["deletedObjects",["{marker}"]]]]]]""";

    private DomainPersistenceSession Stored() => _database.GetCollection<DomainPersistenceSession>("persistenceSessions").Find(x => x.Key == Key).Single();

    private static int Status(IActionResult result) =>
        result switch
        {
            StatusCodeResult status => status.StatusCode,
            ObjectResult obj        => obj.StatusCode ?? 0,
            _                       => 0
        };
}
