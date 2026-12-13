using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public sealed class FundingIpnTests : IDisposable
{
    private readonly FundingTestHost _host = new();

    public void Dispose()
    {
        _host.Dispose();
    }

    [Fact]
    public async Task VerifiedCompletedPayment_CountsNetAfterFee()
    {
        var body = FundingTestHost.Payment("TXN-1", "Completed", "25.00", "5.00", "GBP", "PAYER1", FundingTestHost.DecemberDate);

        var result = await _host.Post(body);

        ((OkResult)result).StatusCode.Should().Be(200);
        _host.Handler.RequestUri.Should().Be(new System.Uri(PaypalIpnVerifier.LiveUrl));
        _host.Handler.RequestBody.Should().Be("cmd=_notify-validate&" + body);
        var stored = _host.Stored().Single();
        stored.TxnId.Should().Be("TXN-1");
        stored.Gross.Should().Be(25.00m);
        stored.Fee.Should().Be(5.00m);
        stored.LondonMonth.Should().Be("2024-12");
        stored.Status.Should().Be("Completed");
        var month = _host.Month();
        month.RaisedPence.Should().Be(2000);
        month.TargetPence.Should().Be(10000);
        month.Percentage.Should().Be(20);
        month.PayerCount.Should().Be(1);
        month.DonateUrl.Should().Be(FundingTestHost.DonateUrl);
        var json = JsonSerializer.Serialize(month);
        json.Should().NotContain("PAYER1");
        json.Should().NotContain("donate@uksf.uk");
    }

    [Fact]
    public async Task DuplicateTxnId_IsCountedOnce()
    {
        var body = FundingTestHost.Payment("TXN-DUP", "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate);

        (await _host.Post(body)).Should().BeOfType<OkResult>();
        (await _host.Post(body)).Should().BeOfType<OkResult>();

        _host.Stored().Should().ContainSingle();
        _host.Month().RaisedPence.Should().Be(950);
    }

    [Fact]
    public async Task InvalidPostback_IsNotStored()
    {
        _host.Handler.ResponseText = "INVALID";

        var result = await _host.Post(FundingTestHost.Payment("TXN-BAD", "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate));

        ((OkResult)result).StatusCode.Should().Be(200);
        _host.Stored().Should().BeEmpty();
        _host.Month().RaisedPence.Should().Be(0);
    }

    [Fact]
    public async Task WrongReceiver_IsNotStored()
    {
        var body = FundingTestHost.Payment(
            "TXN-WRONG",
            "Completed",
            "10.00",
            "0.50",
            "GBP",
            "PAYER1",
            FundingTestHost.DecemberDate,
            receiverEmail: "other@example.com",
            receiverId: "OTHERID"
        );

        (await _host.Post(body)).Should().BeOfType<OkResult>();

        _host.Stored().Should().BeEmpty();
    }

    [Fact]
    public async Task ReceiverIdMatch_IsStored()
    {
        _host.Settings.Funding.Receiver = "MERCHANT123";
        var body = FundingTestHost.Payment(
            "TXN-ID",
            "Completed",
            "10.00",
            "0.00",
            "GBP",
            "PAYER1",
            FundingTestHost.DecemberDate,
            receiverEmail: "other@example.com",
            receiverId: "MERCHANT123"
        );

        await _host.Post(body);

        _host.Stored().Should().ContainSingle();
        _host.Month().RaisedPence.Should().Be(1000);
    }

    [Fact]
    public async Task Refund_IsSubtractedInTheRefundMonth()
    {
        await _host.Post(FundingTestHost.Payment("TXN-PAY", "Completed", "10.00", "0.50", "GBP", "PAYER1", "12:00:00 Jul 15, 2024 PDT"));
        await _host.Post(
            FundingTestHost.Payment("TXN-REF", "Refunded", "-10.00", "-0.50", "GBP", "PAYER1", "12:00:00 Aug 2, 2024 PDT", parentTxnId: "TXN-PAY")
        );

        _host.Clock.Utc = new System.DateTime(2024, 7, 15, 12, 0, 0, System.DateTimeKind.Utc);
        _host.Month().RaisedPence.Should().Be(950);
        _host.Clock.Utc = new System.DateTime(2024, 8, 2, 12, 0, 0, System.DateTimeKind.Utc);
        _host.Month().RaisedPence.Should().Be(-950);
    }

    [Fact]
    public async Task CanceledReversal_RestoresTheNetAmount()
    {
        await _host.Post(FundingTestHost.Payment("TXN-PAY", "Completed", "10.00", "0.40", "GBP", "PAYER1", FundingTestHost.DecemberDate));
        await _host.Post(
            FundingTestHost.Payment("TXN-REV", "Reversed", "-10.00", "-0.40", "GBP", "PAYER1", FundingTestHost.DecemberDate, parentTxnId: "TXN-PAY")
        );
        _host.Month().RaisedPence.Should().Be(0);

        await _host.Post(
            FundingTestHost.Payment("TXN-CANCEL", "Canceled_Reversal", "10.00", "0.40", "GBP", "PAYER1", FundingTestHost.DecemberDate, parentTxnId: "TXN-REV")
        );

        _host.Stored().Should().HaveCount(3);
        _host.Month().RaisedPence.Should().Be(960);
    }

    [Fact]
    public async Task MonthBoundary_2330UtcOnLastDayOfBstMonth_FallsInTheNextLondonMonth()
    {
        await _host.Post(FundingTestHost.Payment("TXN-EDGE", "Completed", "10.00", "1.00", "GBP", "PAYER1", "16:30:00 Aug 31, 2024 PDT"));

        var stored = _host.Stored().Single();
        stored.LondonMonth.Should().Be("2024-09");
        stored.PaidAtUtc.Should().Be(new DateTime(2024, 8, 31, 23, 30, 0, DateTimeKind.Utc));
        _host.Clock.Utc = new DateTime(2024, 8, 31, 22, 30, 0, DateTimeKind.Utc);
        _host.Month().RaisedPence.Should().Be(0);
        _host.Clock.Utc = new DateTime(2024, 8, 31, 23, 30, 0, DateTimeKind.Utc);
        _host.Month().RaisedPence.Should().Be(900);
    }

    [Fact]
    public async Task DistinctPayers_CountEachPayerOnce()
    {
        await _host.Post(FundingTestHost.Payment("TXN-A1", "Completed", "10.00", "1.00", "GBP", "PAYER-A", FundingTestHost.DecemberDate));
        await _host.Post(FundingTestHost.Payment("TXN-A2", "Completed", "5.00", "0.50", "GBP", "PAYER-A", FundingTestHost.DecemberDate));
        await _host.Post(FundingTestHost.Payment("TXN-B1", "Completed", "5.00", "0.50", "GBP", "PAYER-B", FundingTestHost.DecemberDate));

        var month = _host.Month();
        month.PayerCount.Should().Be(2);
        month.RaisedPence.Should().Be(1800);
    }

    [Fact]
    public async Task NonGbpPayment_IsStoredAndNotCounted()
    {
        await _host.Post(FundingTestHost.Payment("TXN-USD", "Completed", "10.00", "1.00", "USD", "PAYER-USD", FundingTestHost.DecemberDate));

        var stored = _host.Stored().Single();
        stored.Currency.Should().Be("USD");
        stored.Gross.Should().Be(10.00m);
        _host.Month().RaisedPence.Should().Be(0);
        _host.Month().PayerCount.Should().Be(0);
        _host.Logger.Verify(x => x.LogWarning(It.Is<string>(message => message.Contains("USD") && message.Contains("not counted"))), Times.Once);
    }

    [Fact]
    public void DaysLeft_On13December_Is19IncludingToday()
    {
        var month = _host.Month();

        month.DaysLeft.Should().Be(19);
        month.MonthName.Should().Be("December");
        month.RaisedPence.Should().Be(0);
        month.TargetPence.Should().Be(10000);
        month.Percentage.Should().Be(0);
        month.PayerCount.Should().Be(0);
    }

    [Fact]
    public async Task NoConfig_StoresNothingAndReturnsTheDefaultTarget()
    {
        _host.Settings.Funding = null;

        var result = await _host.Post(FundingTestHost.Payment("TXN-NONE", "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate));

        ((OkResult)result).StatusCode.Should().Be(200);
        _host.Handler.Calls.Should().Be(0);
        _host.Stored().Should().BeEmpty();
        var month = _host.Month();
        month.RaisedPence.Should().Be(0);
        month.TargetPence.Should().Be(10000);
        month.DonateUrl.Should().Be("");
    }

    [Fact]
    public async Task SandboxFlag_PostsToTheSandboxUrl()
    {
        _host.Settings.Funding.Sandbox = true;

        await _host.Post(FundingTestHost.Payment("TXN-SBX", "Completed", "10.00", "0.00", "GBP", "PAYER1", FundingTestHost.DecemberDate));

        _host.Handler.RequestUri.Should().Be(new System.Uri(PaypalIpnVerifier.SandboxUrl));
        _host.Month().RaisedPence.Should().Be(1000);
    }

    [Fact]
    public async Task PendingThenCompleted_CountsOnce()
    {
        await _host.Post(FundingTestHost.Payment("TXN-ECHECK", "Pending", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate));
        await _host.Post(FundingTestHost.Payment("TXN-ECHECK", "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate));

        _host.Stored().Should().HaveCount(2);
        _host.Stored().Select(x => x.Status).Should().BeEquivalentTo("Pending", "Completed");
        _host.Month().RaisedPence.Should().Be(950);
        _host.Month().PayerCount.Should().Be(1);
    }

    [Fact]
    public async Task PendingAlone_CountsZero()
    {
        await _host.Post(FundingTestHost.Payment("TXN-WAIT", "Pending", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate));

        _host.Stored().Should().ContainSingle();
        _host.Month().RaisedPence.Should().Be(0);
        _host.Month().PayerCount.Should().Be(0);
    }

    [Fact]
    public async Task ConcurrentInsertsOfTheSameMessage_CountOnce()
    {
        _host.Handler.Delay = TimeSpan.FromMilliseconds(200);
        var body = FundingTestHost.Payment("TXN-RACE", "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate);

        await Task.WhenAll(_host.Post(body), _host.Post(body));

        _host.Stored().Should().ContainSingle();
        _host.Month().RaisedPence.Should().Be(950);
    }

    [Fact]
    public async Task UnparsedPaymentDate_IsCountedAtReceivedTime()
    {
        await _host.Post(FundingTestHost.Payment("TXN-ZONE", "Completed", "10.00", "0.50", "GBP", "PAYER1", "12:00:00 Jan 15, 2024 GMT"));

        var stored = _host.Stored().Single();
        stored.LondonMonth.Should().Be("2024-12");
        stored.PaidAtUtc.Should().Be(new DateTime(2024, 12, 13, 12, 0, 0, DateTimeKind.Utc));
        _host.Month().RaisedPence.Should().Be(950);
        _host.Logger.Verify(x => x.LogWarning(It.Is<string>(message => message.Contains("TXN-ZONE") && message.Contains("payment_date"))), Times.Once);
    }

    [Fact]
    public async Task SlowPostback_TimesOutAndStoresNothing()
    {
        using var host = new FundingTestHost(TimeSpan.FromMilliseconds(200));
        host.Handler.Delay = TimeSpan.FromSeconds(5);
        PaypalIpnVerifier.DefaultTimeout.Should().Be(TimeSpan.FromSeconds(10));
        var started = DateTime.UtcNow;

        var result = await host.Post(FundingTestHost.Payment("TXN-SLOW", "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate));

        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(2));
        ((OkResult)result).StatusCode.Should().Be(200);
        host.Stored().Should().BeEmpty();
        host.Month().RaisedPence.Should().Be(0);
    }
}
