using System;
using System.Diagnostics;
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
using UKSF.Api.ArmaServer.Npc.Services;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class PersistenceReceiptStallMongoTests : IDisposable
{
    private readonly IMongoRunner _runner = MongoRunner.Run(
        new MongoRunnerOptions
        {
            Version = MongoVersion.V7, AdditionalArguments = ["--quiet", "--wiredTigerCacheSizeGB", "0.25", "--setParameter", "enableTestCommands=1"]
        }
    );

    private readonly GameServerEventsController _controller;

    public PersistenceReceiptStallMongoTests()
    {
        var settings = MongoClientSettings.FromConnectionString(_runner.ConnectionString);
        settings.RetryWrites = false;
        var client = new MongoClient(settings);
        var database = client.GetDatabase($"persistence-stall-{ObjectId.GenerateNewId()}");
        _controller = ControllerFor(database, Mock.Of<IUksfLogger>());
        client.GetDatabase("admin")
        .RunCommand<BsonDocument>(
            new BsonDocument
            {
                { "configureFailPoint", "failCommand" },
                { "mode", "alwaysOn" },
                {
                    "data", new BsonDocument
                    {
                        {
                            "failCommands", new BsonArray
                            {
                                "insert",
                                "update",
                                "findAndModify"
                            }
                        },
                        {
                            "writeConcernError", new BsonDocument
                            {
                                { "code", 64 },
                                { "codeName", "WriteConcernFailed" },
                                { "errmsg", "waiting for replication timed out" }
                            }
                        }
                    }
                }
            }
        );
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task UnavailableMongo_DeadlineReturnsLogged503WithoutReceipt()
    {
        var settings = MongoClientSettings.FromConnectionString("mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=30000");
        var database = new MongoClient(settings).GetDatabase("unavailable");
        var logger = new Mock<IUksfLogger>();
        var controller = ControllerFor(database, logger.Object);
        Prepare(controller);
        var clock = Stopwatch.StartNew();

        var result = await controller.ReceiveEvent();

        clock.Elapsed.Should().BeGreaterThan(TimeSpan.FromSeconds(8)).And.BeLessThan(TimeSpan.FromSeconds(20));
        result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(503);
        logger.Verify(x => x.LogError(It.IsAny<string>(), It.IsAny<Exception>()), Times.Once);
    }

    [Fact]
    public async Task StalledReplication_Returns503WithNoReceipt()
    {
        Prepare(_controller);
        var result = await _controller.ReceiveEvent();

        var status = result.Should().BeOfType<StatusCodeResult>().Subject;
        status.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        result.Should().NotBeAssignableTo<ObjectResult>();
    }

    private static void Prepare(GameServerEventsController controller)
    {
        var body = """["persistence_save",[["key","Altis_op_iron_anvil"],["sessionId","sess-iron-anvil"],["data",[["objects",[]],["players",[]]]]]]""";
        var bytes = Encoding.UTF8.GetBytes(body);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Body = new System.IO.MemoryStream(bytes);
        httpContext.Request.Headers["X-Api-Port"] = "2302";
        httpContext.Request.Headers["X-Uksf-Protocol"] = "3";
        httpContext.Request.Headers["X-Enqueued-At"] = "2026-10-09T18:14:21.108Z";
        httpContext.Request.Headers["X-Save-Id"] = "save-stall";
        httpContext.Request.Headers["X-Save-Sha256"] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
    }

    private static GameServerEventsController ControllerFor(IMongoDatabase database, IUksfLogger logger)
    {
        var service = new PersistenceSessionsService(new PersistenceSessionsContext(new MongoCollectionFactory(database), database), logger);
        var handler = new GameServerEventHandler(
            Mock.Of<IGameServerProcessManager>(),
            Mock.Of<IGameServersContext>(),
            Mock.Of<IPublishEndpoint>(),
            Mock.Of<IMissionStatsService>(),
            Mock.Of<IPerformanceService>(),
            service,
            logger,
            Mock.Of<INpcBrokerService>(),
            Mock.Of<IMissionSessionCaptureService>()
        );
        return new GameServerEventsController(handler, Mock.Of<IServiceScopeFactory>(), logger);
    }
}
