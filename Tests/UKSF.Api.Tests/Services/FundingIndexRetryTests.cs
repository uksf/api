using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Tests.Services;

public sealed class FundingIndexRetryTests
{
    private static readonly AppSettings Settings = new()
    {
        Funding = new AppSettings.FundingConfig { Receiver = FundingTestHost.Receiver, PayerKey = "test-payer-key" }
    };

    [Fact]
    public async Task IndexCreationThrowsOnce_PostReturns500ThenDuplicatePostStoresOneRow()
    {
        using var runner = TestMongo.Start();
        var database = new MongoClient(runner.ConnectionString).GetDatabase($"funding-retry-{ObjectId.GenerateNewId()}");
        var logger = new Mock<IUksfLogger>();
        var indexes = new ThrowsOnceIndexes(database, logger.Object);
        var context = new FundingTransactionContext(new MongoCollectionFactory(database), new Mock<IEventBus>().Object);
        var service = new FundingService(
            context,
            new PaypalIpnVerifier(new PaypalPostbackHandler()),
            indexes,
            Settings,
            new FixedClock(new DateTime(2024, 12, 13, 12, 0, 0, DateTimeKind.Utc)),
            logger.Object
        );
        var controller = new FundingController(service, logger.Object);
        var body = FundingTestHost.Payment(FundingTestHost.Txn("RETRY"), "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate);

        var failed = await Post(controller, body);

        ((StatusCodeResult)failed).StatusCode.Should().Be(500);
        context.Get().Should().BeEmpty();
        indexes.Ready.Should().BeFalse();
        logger.Verify(x => x.LogError("Failed to create funding indexes: MongoException"), Times.Once);

        (await Post(controller, body)).Should().BeOfType<OkResult>();
        (await Post(controller, body)).Should().BeOfType<OkResult>();

        context.Get().Should().ContainSingle();
        indexes.Ready.Should().BeTrue();
        context.Get().Single().TxnId.Should().Be(FundingTestHost.Txn("RETRY"));
    }

    [Fact]
    public async Task StartAsync_IndexFailureLeavesReadyFalseAndDoesNotThrow()
    {
        using var runner = TestMongo.Start();
        var database = new MongoClient(runner.ConnectionString).GetDatabase($"funding-down-{ObjectId.GenerateNewId()}");
        var logger = new Mock<IUksfLogger>();
        var indexes = new ThrowsOnceIndexes(database, logger.Object, int.MaxValue);

        var act = () => indexes.StartAsync(CancellationToken.None);

        await act.Should().NotThrowAsync();
        indexes.Ready.Should().BeFalse();
        logger.Verify(x => x.LogError("Failed to create funding indexes: MongoException"), Times.Once);
    }

    [Fact]
    public async Task SharedReadiness_HostedSuccessIsVisibleToReceive()
    {
        using var runner = TestMongo.Start();
        var database = new MongoClient(runner.ConnectionString).GetDatabase($"funding-ready-{ObjectId.GenerateNewId()}");
        var logger = new Mock<IUksfLogger>().Object;
        var readiness = new FundingIndexReadiness();
        var hosted = new FundingIndexes(database, logger, readiness, Settings);
        var receive = new FundingIndexes(database, logger, readiness, Settings);

        await hosted.StartAsync(CancellationToken.None);

        receive.Ready.Should().BeTrue();
        (await receive.EnsureAsync()).Should().BeTrue();
        var indexes = await (await database.GetCollection<UKSF.Api.Core.Models.Domain.DomainFundingTransaction>(FundingTransactionContext.CollectionName)
                                           .Indexes.ListAsync()).ToListAsync();
        indexes.Should().Contain(index => index["name"].AsString == "ix_txnId_status" && index["unique"].AsBoolean);
    }

    private static async Task<IActionResult> Post(FundingController controller, string body)
    {
        var http = new DefaultHttpContext();
        http.Request.Body = new System.IO.MemoryStream(Encoding.Latin1.GetBytes(body));
        http.Request.ContentType = "application/x-www-form-urlencoded";
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return await controller.ReceiveIpn();
    }

    private sealed class ThrowsOnceIndexes : FundingIndexes
    {
        private int _remaining;

        public ThrowsOnceIndexes(IMongoDatabase database, IUksfLogger logger, int remaining = 1) : base(database, logger, new FundingIndexReadiness(), Settings)
        {
            _remaining = remaining;
        }

        protected override Task CreateAsync(CancellationToken cancellationToken)
        {
            if (_remaining > 0)
            {
                _remaining--;
                throw new MongoException("index create failed");
            }

            return base.CreateAsync(cancellationToken);
        }
    }
}
