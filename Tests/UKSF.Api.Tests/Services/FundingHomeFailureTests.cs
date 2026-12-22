using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public sealed class FundingHomeFailureTests : IDisposable
{
    private const string ConnectionSecret = "mongodb://funding-user:month-read-secret@db.example:27017/uksf";
    private readonly FundingTestHost _host = new();

    public void Dispose()
    {
        _host.Dispose();
    }

    [Fact]
    public void EmptyMonth_MatchesTheHomeContract()
    {
        var month = _host.Month();

        month.RaisedPence.Should().Be(0);
        month.TargetPence.Should().Be(10000);
        month.Percentage.Should().Be(0);
        month.PayerCount.Should().Be(0);
        month.DaysLeft.Should().Be(19);
        month.MonthName.Should().Be("December");
        month.DonateUrl.Should().Be(FundingTestHost.DonateUrl);
        var json = JsonSerializer.Serialize(month, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        using var document = JsonDocument.Parse(json);
        document.RootElement.EnumerateObject()
                .Select(property => property.Name)
                .Should()
                .Equal("raisedPence", "targetPence", "percentage", "payerCount", "daysLeft", "monthName", "donateUrl");
        json.Should().NotContain("PAYER1");
        json.Should().NotContain(FundingTestHost.Receiver);
    }

    [Fact]
    public void MonthReadFailure_FailsWithoutTheConnectionString()
    {
        var context = new Mock<IFundingTransactionContext>();
        context.Setup(x => x.GetForMonth(It.IsAny<string>())).Throws(new InvalidOperationException(ConnectionSecret));
        var logger = new Mock<IUksfLogger>();
        var service = new FundingService(
            context.Object,
            new Mock<IPaypalIpnVerifier>().Object,
            new Mock<IFundingIndexes>().Object,
            _host.Settings,
            _host.Clock,
            logger.Object
        );

        var failure = service.Invoking(x => x.CurrentMonth()).Should().Throw<UksfException>().Which;

        failure.StatusCode.Should().Be(503);
        failure.ToString().Should().NotContain(ConnectionSecret);
        logger.Verify(x => x.LogError("Funding month could not be read"), Times.Once);
        logger.Verify(x => x.LogError(It.Is<string>(message => message.Contains(ConnectionSecret))), Times.Never);
        logger.Verify(x => x.LogError(It.IsAny<string>(), It.IsAny<Exception>()), Times.Never);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void MissingReceiver_ReportsNoFundingInsteadOfAZeroMonth(string receiver)
    {
        _host.Settings.Funding.Receiver = receiver;

        _host.Invoking(x => x.Month()).Should().Throw<NotFoundException>().Which.StatusCode.Should().Be(404);
    }

    [Fact]
    public void MissingFundingSection_ReportsNoFundingInsteadOfAZeroMonth()
    {
        _host.Settings.Funding = null;

        _host.Invoking(x => x.Month()).Should().Throw<NotFoundException>().Which.StatusCode.Should().Be(404);
    }

    [Fact]
    public async Task PaypalTimeout_DoesNotFailTheMonthOrLogTheBody()
    {
        using var host = new FundingTestHost(TimeSpan.FromMilliseconds(50));
        host.Handler.Delay = TimeSpan.FromSeconds(5);
        var body = FundingTestHost.Payment(FundingTestHost.Txn("SLOW"), "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate);

        var result = await host.Post(body);

        ((StatusCodeResult)result).StatusCode.Should().Be(500);
        host.Month().RaisedPence.Should().Be(0);
        host.Month().TargetPence.Should().Be(10000);
        host.Month().DonateUrl.Should().Be(FundingTestHost.DonateUrl);
        host.Logger.Verify(x => x.LogError(It.Is<string>(message => message.Contains("PAYER1") || message.Contains(body))), Times.Never);
        host.Logger.Verify(x => x.LogError(It.IsAny<string>(), It.IsAny<Exception>()), Times.Never);
        host.Logger.Verify(x => x.LogWarning(It.Is<string>(message => message.Contains("PAYER1") || message.Contains(body))), Times.Never);
    }

    [Fact]
    public async Task MissingProductionPayerKey_DoesNotStoreOrLeakAndMonthStillReads()
    {
        _host.Settings.Environment = "Production";
        _host.Settings.Funding.PayerKey = null;
        var body = FundingTestHost.Payment(FundingTestHost.Txn("NOKEY"), "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate);

        var result = await _host.Post(body);

        ((StatusCodeResult)result).StatusCode.Should().Be(500);
        _host.Stored().Should().BeEmpty();
        _host.Month().RaisedPence.Should().Be(0);
        _host.Month().DonateUrl.Should().Be(FundingTestHost.DonateUrl);
        _host.Logger.Verify(
            x => x.LogError(
                It.IsAny<string>(),
                It.Is<Exception>(exception => exception.ToString().Contains("PAYER1") || exception.ToString().Contains("uksf-funding-payer-dev"))
            ),
            Times.Never
        );
    }
}
