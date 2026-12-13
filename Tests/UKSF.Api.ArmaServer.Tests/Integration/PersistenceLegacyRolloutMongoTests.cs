using System;
using System.Collections.Concurrent;
using System.Linq;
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
using MongoDB.Driver.Core.Events;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.ArmaServer.Npc.Services;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class PersistenceLegacyRolloutMongoTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 10, 9, 18, 14, 21, 108, DateTimeKind.Utc);
    private const string Key = "Altis_op_iron_anvil";
    private const string SaveId = "00000000000000ab19f3c2e1a0b4d8e70000000000000001";

    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly IMongoDatabase _database;
    private readonly ConcurrentQueue<BsonDocument> _commands = new();
    private readonly GameServerEventsController _controller;

    public PersistenceLegacyRolloutMongoTests()
    {
        var settings = MongoClientSettings.FromConnectionString(_runner.ConnectionString);
        settings.ClusterConfigurator = builder =>
            builder.Subscribe<CommandStartedEvent>(command => _commands.Enqueue(command.Command.DeepClone().AsBsonDocument));
        _database = new MongoClient(settings).GetDatabase($"persistence-rollout-{ObjectId.GenerateNewId()}");
        var service = new PersistenceSessionsService(new PersistenceSessionsContext(new MongoCollectionFactory(_database), _database), Mock.Of<IUksfLogger>());
        var handler = new GameServerEventHandler(
            Mock.Of<IGameServerProcessManager>(),
            Mock.Of<IGameServersContext>(),
            Mock.Of<IPublishEndpoint>(),
            Mock.Of<IMissionStatsService>(),
            Mock.Of<IPerformanceService>(),
            service,
            Mock.Of<IUksfLogger>(),
            Mock.Of<INpcBrokerService>(),
            Mock.Of<IMissionSessionCaptureService>()
        );
        _controller = new GameServerEventsController(handler, Mock.Of<IServiceScopeFactory>(), Mock.Of<IUksfLogger>());
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task Protocol3ThenNewerProtocol2_Returns200_AndClearsTheReceiptInTheStoredSave()
    {
        var v3 = await Post("3", Body("crate_ammo_v3"), T0, SaveId);
        var v2 = await Post("2", Body("crate_ammo_v2"), T0.AddMinutes(5), saveId: null);

        v3.Should().BeOfType<OkObjectResult>();
        v2.Should().BeOfType<OkResult>();
        var stored = Stored();
        stored.DeletedObjects.Should().Equal("crate_ammo_v2");
        stored.SaveId.Should().BeNullOrEmpty();
        stored.BodySha256.Should().BeNullOrEmpty();
        stored.LegacyBodySha256.Should().Be(Digest(Body("crate_ammo_v2")));
        stored.ServerPort.Should().Be(2302);
        stored.SaveEnqueuedAt.Should().Be(T0.AddMinutes(5));
    }

    [Fact]
    public async Task Protocol3ThenOlderProtocol2_Returns200_AndKeepsTheReceiptSave()
    {
        var v3 = await Post("3", Body("crate_ammo_v3"), T0.AddMinutes(5), SaveId);
        var v2 = await Post("2", Body("crate_ammo_v2"), T0, saveId: null);

        v3.Should().BeOfType<OkObjectResult>();
        v2.Should().BeOfType<OkResult>();
        var stored = Stored();
        stored.DeletedObjects.Should().Equal("crate_ammo_v3");
        stored.SaveId.Should().Be(SaveId);
        stored.BodySha256.Should().HaveLength(64);
    }

    [Fact]
    public async Task Protocol3ThenUnversionedProtocol2_Returns200_AndReplacesTheReceiptSave()
    {
        await Post("3", Body("crate_ammo_v3"), T0, SaveId);

        var fenced = await Post("2", Body("crate_ammo_unstamped"), enqueuedAt: null, saveId: null);

        fenced.Should().BeOfType<OkResult>();
        Stored().DeletedObjects.Should().Equal("crate_ammo_unstamped");
        Stored().SaveId.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task NewerProtocol2ThenOlderProtocol2_Returns200_AndKeepsTheNewerSave()
    {
        var newer = await Post("2", Body("crate_ammo_newer"), T0.AddMinutes(5), saveId: null);
        var older = await Post("2", Body("crate_ammo_older"), T0, saveId: null);

        newer.Should().BeOfType<OkResult>();
        older.Should().BeOfType<OkResult>();
        Stored().DeletedObjects.Should().Equal("crate_ammo_newer");
    }

    [Fact]
    public async Task PreDeployDocument_EqualTimestampRetry_IsAcknowledgedWithoutDigest()
    {
        var raw = new BsonDocument
        {
            { "_id", ObjectId.GenerateNewId() },
            { "key", Key },
            { "savedAt", DateTime.UtcNow },
            { "saveEnqueuedAt", T0 },
            { "deletedObjects", new BsonArray { "crate_ammo_same" } }
        };
        await _database.GetCollection<BsonDocument>("persistenceSessions").InsertOneAsync(raw);

        var retry = await Post("2", Body("crate_ammo_same"), T0, saveId: null);

        retry.Should().BeOfType<OkResult>();
        Stored().DeletedObjects.Should().Equal("crate_ammo_same");
        Stored().LegacyBodySha256.Should().BeNullOrEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Protocol3EqualTimestampWithDifferentBytes_IsRejectedWithoutReceipt(bool sameId)
    {
        await Post("3", Body("crate_ammo_first"), T0, SaveId);

        var result = await Post("3", Body("crate_ammo_retry"), T0, sameId ? SaveId : "different-id");

        result.Should().BeOfType<UnprocessableEntityObjectResult>().Which.StatusCode.Should().Be(422);
        Stored().DeletedObjects.Should().Equal("crate_ammo_first");
        Stored().SaveId.Should().Be(SaveId);
    }

    [Fact]
    public async Task Protocol2IdenticalRetry_Returns200_AndStoresTheBodyDigest()
    {
        var body = Body("crate_ammo_same");
        var first = await Post("2", body, T0, saveId: null);
        _commands.Clear();
        var retry = await Post("2", body, T0, saveId: null);

        first.Should().BeOfType<OkResult>();
        retry.Should().BeOfType<OkResult>();
        var finds = _commands.Where(command => command.Contains("find")).ToList();
        finds.Should().NotBeEmpty();
        finds.Should().OnlyContain(command => command["filter"].AsBsonDocument.Contains("key"));
        _commands.Should().NotContain(command => command.Contains("aggregate"));
        Stored().DeletedObjects.Should().Equal("crate_ammo_same");
        Stored().LegacyBodySha256.Should().Be(Digest(body));
    }

    [Fact]
    public async Task Protocol2DifferentBytesAtTheSameEnqueueTime_Returns422_AndKeepsTheOriginalPayload()
    {
        var first = await Post("2", Body("crate_ammo_first"), T0, saveId: null);
        var retry = await Post("2", Body("crate_ammo_retry"), T0, saveId: null);

        first.Should().BeOfType<OkResult>();
        retry.Should().BeOfType<UnprocessableEntityObjectResult>().Which.StatusCode.Should().Be(422);
        Stored().DeletedObjects.Should().Equal("crate_ammo_first");
        Stored().LegacyBodySha256.Should().Be(Digest(Body("crate_ammo_first")));
    }

    private async Task<IActionResult> Post(string protocol, string body, DateTime? enqueuedAt, string saveId)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Body = new System.IO.MemoryStream(bytes);
        httpContext.Request.Headers["X-Api-Port"] = "2302";
        httpContext.Request.Headers["X-Uksf-Protocol"] = protocol;
        if (enqueuedAt is not null)
        {
            httpContext.Request.Headers["X-Enqueued-At"] = enqueuedAt.Value.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        }

        if (saveId is not null)
        {
            httpContext.Request.Headers["X-Save-Id"] = saveId;
            httpContext.Request.Headers["X-Save-Sha256"] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }

        _controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        return await _controller.ReceiveEvent();
    }

    private static string Body(string marker) =>
        $"""["persistence_save",[["key","{Key}"],["sessionId","sess-iron-anvil"],["data",[["objects",[]],["players",[]],["deletedObjects",["{marker}"]]]]]]""";

    private DomainPersistenceSession Stored() => _database.GetCollection<DomainPersistenceSession>("persistenceSessions").Find(x => x.Key == Key).Single();

    private static string Digest(string body) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
}
