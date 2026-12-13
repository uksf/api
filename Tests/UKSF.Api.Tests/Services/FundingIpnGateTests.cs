using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public sealed class FundingIpnGateTests : IDisposable
{
    private readonly FundingTestHost _host = new();

    public void Dispose()
    {
        _host.Dispose();
    }

    [Fact]
    public async Task PaymentAndFullRefundInTheSameMonth_CountsZeroPayers()
    {
        await _host.Post(Pay("FULLPAY", gross: "10.00", fee: "0.50"));
        await _host.Post(Pay("FULLREF", "Refunded", "-10.00", "-0.50", parent: "FULLPAY"));

        var month = _host.Month();
        month.RaisedPence.Should().Be(0);
        month.PayerCount.Should().Be(0);
    }

    [Fact]
    public async Task PartialRefund_CountsTheRemainingNetAndThePayer()
    {
        await _host.Post(Pay("PARTPAY", gross: "10.00", fee: "0.50"));
        await _host.Post(Pay("PARTREF", "Refunded", "-4.00", "-0.20", parent: "PARTPAY"));

        var month = _host.Month();
        month.RaisedPence.Should().Be(570);
        month.PayerCount.Should().Be(1);
    }

    [Fact]
    public async Task RefundWithoutFee_CountsGrossAndLogsTheTxnId()
    {
        var result = await _host.Post(Pay("NOFEE", "Refunded", "-10.00", omitFee: true));

        ((OkResult)result).StatusCode.Should().Be(200);
        _host.Month().RaisedPence.Should().Be(-1000);
        _host.Logger.Verify(x => x.LogWarning($"Funding IPN {FundingTestHost.Txn("NOFEE")} refund fee was absent or positive"), Times.Once);
    }

    [Fact]
    public async Task RefundWithPositiveFee_SubtractsTheReportedFee()
    {
        var result = await _host.Post(Pay("POSFEE", "Refunded", "-10.00", "0.50"));

        ((OkResult)result).StatusCode.Should().Be(200);
        _host.Stored().Single().Fee.Should().Be(0.50m);
        _host.Month().RaisedPence.Should().Be(-1050);
        _host.Logger.Verify(x => x.LogWarning($"Funding IPN {FundingTestHost.Txn("POSFEE")} refund fee was absent or positive"), Times.Once);
    }

    [Fact]
    public async Task UnparseableFee_IsRejected()
    {
        var result = await _host.Post(Pay("BADFEE", fee: "abc"));

        ((OkResult)result).StatusCode.Should().Be(200);
        _host.Stored().Should().BeEmpty();
        _host.Logger.Verify(x => x.LogWarning("Funding IPN rejected: mc_fee was not a number"), Times.Once);
        LoggedText(_host.Logger).Should().NotContain("abc");
    }

    [Fact]
    public async Task OversizedBody_IsRejectedBeforePostback()
    {
        var body = new string('a', 20 * 1024);

        var result = await _host.Post(body);

        ((OkResult)result).StatusCode.Should().Be(200);
        _host.Handler.Calls.Should().Be(0);
        _host.Stored().Should().BeEmpty();
        _host.Logger.Verify(x => x.LogWarning("Funding IPN rejected: body too large"), Times.Once);
        LoggedText(_host.Logger).Should().NotContain(body);
    }

    [Fact]
    public async Task ForgedTxnId_IsRejectedWithoutLoggingCallerText()
    {
        var body = "txn_id=X\nFORGED&payment_status=Completed&mc_gross=10.00&mc_currency=GBP&receiver_email=donate@uksf.uk";

        var result = await _host.Post(body);

        ((OkResult)result).StatusCode.Should().Be(200);
        _host.Handler.Calls.Should().Be(0);
        _host.Stored().Should().BeEmpty();
        LoggedText(_host.Logger).Should().NotContain("FORGED");
        _host.Logger.Verify(x => x.LogWarning("Funding IPN rejected: txn_id was not valid"), Times.Once);
    }

    [Fact]
    public async Task VerifierThrow_Returns500AndRetryStoresTheRow()
    {
        var body = Pay("RETRY");
        _host.Handler.Exception = new HttpRequestException("postback down");

        var failed = await _host.Post(body);

        ((StatusCodeResult)failed).StatusCode.Should().Be(500);
        _host.Stored().Should().BeEmpty();

        _host.Handler.Exception = null;
        var stored = await _host.Post(body);

        ((OkResult)stored).StatusCode.Should().Be(200);
        _host.Stored().Single().TxnId.Should().Be(FundingTestHost.Txn("RETRY"));
        _host.Month().RaisedPence.Should().Be(950);
    }

    [Fact]
    public async Task PayPalNonSuccess_Returns500()
    {
        _host.Handler.StatusCode = HttpStatusCode.ServiceUnavailable;

        var result = await _host.Post(Pay("DOWN"));

        ((StatusCodeResult)result).StatusCode.Should().Be(500);
        _host.Handler.Calls.Should().Be(1);
        _host.Stored().Should().BeEmpty();
    }

    [Fact]
    public async Task Redirect_IsNotFollowed()
    {
        _host.Handler.StatusCode = HttpStatusCode.Redirect;
        _host.Handler.RedirectLocation = new Uri("https://evil.example/collect");

        var result = await _host.Post(Pay("REDIR"));

        ((StatusCodeResult)result).StatusCode.Should().Be(500);
        _host.Handler.Calls.Should().Be(1);
        _host.Handler.RequestUri.Should().Be(new Uri(PaypalIpnVerifier.LiveUrl));
        _host.Stored().Should().BeEmpty();
    }

    [Fact]
    public async Task MongoConnectionFailure_Returns500()
    {
        using var host = new FundingTestHost(addThrowsConnection: true);

        var result = await host.Post(Pay("MONGO"));

        ((StatusCodeResult)result).StatusCode.Should().Be(500);
        host.Handler.Calls.Should().Be(1);
        host.Stored().Should().BeEmpty();
    }

    [Fact]
    public async Task SlowPostback_TimesOutAndStoresNothing()
    {
        using var host = new FundingTestHost(TimeSpan.FromMilliseconds(200));
        host.Handler.Delay = TimeSpan.FromSeconds(5);
        PaypalIpnVerifier.DefaultTimeout.Should().Be(TimeSpan.FromSeconds(10));

        var result = await host.Post(Pay("SLOW"));

        host.Handler.Calls.Should().Be(0);
        ((StatusCodeResult)result).StatusCode.Should().Be(500);
        host.Stored().Should().BeEmpty();
        host.Month().RaisedPence.Should().Be(0);
    }

    [Fact]
    public async Task Windows1252Body_PostbackIsByteExact()
    {
        var text = Pay("BYTES");
        var body = Encoding.Latin1.GetBytes(text).Concat(new byte[] { (byte)'&', (byte)'x', (byte)'=', 0x80, 0xFF }).ToArray();
        var expected = Encoding.ASCII.GetBytes("cmd=_notify-validate&").Concat(body).ToArray();

        var result = await _host.Post(body);

        ((OkResult)result).StatusCode.Should().Be(200);
        _host.Handler.Calls.Should().Be(1);
        _host.Handler.RequestBytes.Should().Equal(expected);
        _host.Stored().Should().ContainSingle();
    }

    [Fact]
    public async Task StoredDocument_OmitsPayerEmailAndRawFields()
    {
        var body = Pay("PII") + "&payer_email=secret%40example.com&first_name=Ada&address_street=1+High+Street";

        await _host.Post(body);

        var stored = _host.Stored().Single();
        stored.TxnId.Should().Be(FundingTestHost.Txn("PII"));
        var raw = _host.Raw().Single();
        raw["txnId"].AsString.Should().Be(FundingTestHost.Txn("PII"));
        var json = raw.ToString();
        json.Should().NotContain("payer_email");
        json.Should().NotContain("payerEmail");
        json.Should().NotContain("secret@example.com");
        json.Should().NotContain("Ada");
        json.Should().NotContain("rawFields");
        json.Should().NotContain("RawFields");
        raw.Contains("rawFields").Should().BeFalse();
    }

    private static string Pay(
        string label,
        string status = "Completed",
        string gross = "10.00",
        string fee = "0.50",
        string parent = null,
        bool omitFee = false
    )
    {
        return FundingTestHost.Payment(
            FundingTestHost.Txn(label),
            status,
            gross,
            fee,
            "GBP",
            "PAYER1",
            FundingTestHost.DecemberDate,
            parent is null ? null : FundingTestHost.Txn(parent),
            omitFee: omitFee
        );
    }

    private static string LoggedText(Mock<IUksfLogger> logger)
    {
        return string.Join(
            "\n",
            logger.Invocations.SelectMany(invocation => invocation.Arguments)
                  .Select(argument => argument switch
                      {
                          string text         => text,
                          Exception exception => exception.ToString(),
                          _                   => ""
                      }
                  )
        );
    }
}
