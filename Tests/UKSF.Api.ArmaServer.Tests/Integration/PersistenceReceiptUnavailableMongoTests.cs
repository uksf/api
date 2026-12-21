using System;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class PersistenceReceiptUnavailableMongoTests
{
    [Fact]
    public async Task UnavailableMongo_DeadlineReturnsLogged503WithoutReceipt()
    {
        var settings = MongoClientSettings.FromConnectionString("mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=30000");
        var database = new MongoClient(settings).GetDatabase("unavailable");
        var logger = new Mock<IUksfLogger>();
        var controller = PersistenceReceiptStallMongoTests.ControllerFor(database, logger.Object);
        PersistenceReceiptStallMongoTests.Prepare(controller);
        var clock = Stopwatch.StartNew();

        var result = await controller.ReceiveEvent();

        clock.Elapsed.Should().BeGreaterThan(TimeSpan.FromSeconds(8)).And.BeLessThan(TimeSpan.FromSeconds(20));
        result.Should().BeOfType<Microsoft.AspNetCore.Mvc.StatusCodeResult>().Which.StatusCode.Should().Be(503);
        logger.Verify(x => x.LogError(It.IsAny<string>(), It.IsAny<Exception>()), Times.Once);
    }
}
