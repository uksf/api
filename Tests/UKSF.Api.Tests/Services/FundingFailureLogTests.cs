using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Servers;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public sealed class FundingFailureLogTests
{
    private const string Secret = "mongodb://funding-user:secret@db.example:27017/uksf";
    private const string Body = "txn_id=ABCDEFGHIJKLMNOPQ&receiver_email=donate%40uksf.uk&mc_gross=10.00&payer_id=PAYER1";
    private readonly Mock<IFundingTransactionContext> _context = new();
    private readonly Mock<IFundingIndexes> _indexes = new();
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly Mock<IPaypalIpnVerifier> _verifier = new();
    private readonly FundingService _service;

    public FundingFailureLogTests()
    {
        _indexes.Setup(x => x.EnsureAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _verifier.Setup(x => x.Verify(Body, false)).ReturnsAsync(PaypalIpnVerification.Verified);
        var settings = new AppSettings { Funding = new AppSettings.FundingConfig { Receiver = FundingTestHost.Receiver, PayerKey = "test-payer-key" } };
        _service = new FundingService(_context.Object, _verifier.Object, _indexes.Object, settings, new FixedClock(DateTime.UnixEpoch), _logger.Object);
    }

    [Fact]
    public async Task UnexpectedIpnFailure_LogsTheExceptionType()
    {
        var funding = new Mock<IFundingService>();
        funding.Setup(x => x.Receive(It.IsAny<string>())).ThrowsAsync(new InvalidOperationException(Secret));
        var controller = new FundingController(funding.Object, _logger.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.ReceiveIpn();

        ((StatusCodeResult)result).StatusCode.Should().Be(500);
        LoggedErrors().Should().Equal("Funding IPN failed: InvalidOperationException");
    }

    [Fact]
    public async Task PostbackFailure_LogsTheExceptionType()
    {
        _verifier.Setup(x => x.Verify(Body, false)).ThrowsAsync(new HttpRequestException(Secret));

        (await _service.Receive(Body)).Should().Be(FundingIpnOutcome.Transient);

        LoggedErrors().Should().Equal("Funding IPN verification failed for ABCDEFGHIJKLMNOPQ: HttpRequestException");
    }

    [Fact]
    public async Task StoreFailure_LogsTheExceptionTypeAndServerCode()
    {
        _context.Setup(x => x.Add(It.IsAny<DomainFundingTransaction>())).ThrowsAsync(ServerFailure(13));

        (await _service.Receive(Body)).Should().Be(FundingIpnOutcome.Transient);

        LoggedErrors().Should().Equal("Funding IPN store failed: MongoCommandException 13");
    }

    [Fact]
    public async Task StoreConnectionFailure_LogsTheExceptionTypeWithoutACode()
    {
        _context.Setup(x => x.Add(It.IsAny<DomainFundingTransaction>())).ThrowsAsync(new MongoConnectionException(Connection(), Secret));

        (await _service.Receive(Body)).Should().Be(FundingIpnOutcome.Transient);

        LoggedErrors().Should().Equal("Funding IPN store failed: MongoConnectionException");
    }

    [Fact]
    public void MonthReadFailure_LogsTheExceptionType()
    {
        _context.Setup(x => x.GetForMonth("1970-01")).Throws(new FormatException(Secret));

        var failure = _service.Invoking(x => x.CurrentMonth()).Should().Throw<UksfException>().Which;

        failure.StatusCode.Should().Be(503);
        failure.ToString().Should().NotContain(Secret);
        LoggedErrors().Should().Equal("Funding month could not be read: FormatException");
    }

    [Fact]
    public async Task IndexFailure_LogsTheExceptionTypeAndServerCode()
    {
        var database = new Mock<IMongoDatabase>();
        database.Setup(x => x.GetCollection<DomainFundingTransaction>("fundingTransactions", null)).Throws(ServerFailure(85));
        var indexes = new FundingIndexes(database.Object, _logger.Object, new FundingIndexReadiness(), new AppSettings());

        (await indexes.EnsureAsync()).Should().BeFalse();

        LoggedErrors().Should().Equal("Failed to create funding indexes: MongoCommandException 85");
    }

    private static MongoCommandException ServerFailure(int code)
    {
        return new MongoCommandException(Connection(), Secret, new BsonDocument("ping", 1), new BsonDocument { { "code", code }, { "errmsg", Secret } });
    }

    private static ConnectionId Connection()
    {
        return new ConnectionId(new ServerId(new ClusterId(), new DnsEndPoint("127.0.0.1", 27017)));
    }

    private string[] LoggedErrors()
    {
        return _logger.Invocations.Where(x => x.Method.Name == nameof(IUksfLogger.LogError)).Select(x => string.Join(" ", x.Arguments)).ToArray();
    }
}
