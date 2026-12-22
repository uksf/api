using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public sealed class FundingIpnIntakeTests
{
    private readonly Mock<IFundingTransactionContext> _context = new();
    private readonly Mock<IFundingIndexes> _indexes = new();
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly Mock<IPaypalIpnVerifier> _verifier = new();

    public static IEnumerable<object[]> BodiesNotForTheReceiver()
    {
        yield return ["oversize", new string('a', 16 * 1024 + 1)];
        yield return ["empty", ""];
        yield return ["no txn_id", "receiver_email=donate%40uksf.uk"];
        yield return ["short txn_id", "txn_id=ABC&receiver_email=donate%40uksf.uk"];
        yield return ["txn_id with a trailing newline", "txn_id=ABCDEFGHIJKLMNOPQ%0A&receiver_email=donate%40uksf.uk"];
        yield return ["wrong receiver", "txn_id=ABCDEFGHIJKLMNOPQ&receiver_email=other%40example.com"];
    }

    [Theory]
    [MemberData(nameof(BodiesNotForTheReceiver))]
    public async Task BodyNotForTheReceiver_IsAcceptedWithoutLogDatabaseOrPostback(string input, string body)
    {
        var result = await Post(FundingTestHost.Receiver, body);

        result.Should().BeOfType<OkResult>(input);
        AssertUntouched();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task ReceiverNotConfigured_IsAcceptedWithoutLogDatabaseOrPostback(string receiver)
    {
        var result = await Post(receiver, "txn_id=ABCDEFGHIJKLMNOPQ&receiver_email=");

        result.Should().BeOfType<OkResult>();
        AssertUntouched();
    }

    [Fact]
    public async Task BodyReadFailure_ReachesTheSharedMiddlewareWithoutAFundingLog()
    {
        var body = new Mock<Stream>();
        body.Setup(x => x.ReadAsync(It.IsAny<Memory<byte>>(), It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("connection reset"));

        var act = () => Post(FundingTestHost.Receiver, body.Object);

        await act.Should().ThrowAsync<IOException>().WithMessage("connection reset");
        AssertUntouched();
    }

    [Fact]
    public async Task UnverifiedMessage_DoesNotTouchTheDatabase()
    {
        _verifier.Setup(x => x.Verify(It.IsAny<string>(), false)).ReturnsAsync(PaypalIpnVerification.Invalid);

        var result = await Post(FundingTestHost.Receiver, "txn_id=ABCDEFGHIJKLMNOPQ&receiver_email=donate%40uksf.uk");

        result.Should().BeOfType<OkResult>();
        _verifier.Verify(x => x.Verify(It.IsAny<string>(), false), Times.Once);
        _indexes.VerifyNoOtherCalls();
        _context.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("", 500, 0)]
    [InlineData("<html>Down for maintenance</html>", 500, 0)]
    [InlineData("INVALID", 200, 0)]
    [InlineData("VERIFIED\n", 200, 1)]
    public async Task PostbackReply_DecidesTheResponseAndTheStoredRows(string reply, int status, int rows)
    {
        using var host = new FundingTestHost();
        host.Handler.ResponseText = reply;

        var result = await host.Post(Payment("REPLY"));

        ((StatusCodeResult)result).StatusCode.Should().Be(status);
        host.Stored().Should().HaveCount(rows);
    }

    [Fact]
    public async Task FifthConcurrentPostback_Returns500AtOnceAndIsStoredOnRetry()
    {
        using var host = new FundingTestHost();
        host.Handler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new[] { "HELD1", "HELD2", "HELD3", "HELD4" }.Select(label => host.Post(Payment(label))).ToList();

        var refused = await host.Post(Payment("FIFTH")).WaitAsync(TimeSpan.FromSeconds(5));

        ((StatusCodeResult)refused).StatusCode.Should().Be(500);
        host.Handler.Calls.Should().Be(4);
        host.Handler.Gate.SetResult();
        (await Task.WhenAll(held)).Should().AllBeOfType<OkResult>();
        (await host.Post(Payment("FIFTH"))).Should().BeOfType<OkResult>();
        host.Stored().Should().HaveCount(5);
    }

    [Fact]
    public async Task FailedPostbacks_DoNotUseUpTheConcurrentPostbacks()
    {
        using var host = new FundingTestHost();
        host.Handler.Exception = new HttpRequestException("postback down");
        foreach (var label in new[] { "F1", "F2", "F3", "F4", "F5" })
        {
            await host.Post(Payment(label));
        }

        host.Handler.Exception = null;
        await host.Post(Payment("AFTER"));

        host.Handler.Calls.Should().Be(6);
        host.Stored().Single().TxnId.Should().Be("AFTER000000000000");
    }

    [Theory]
    [InlineData("Development", null)]
    [InlineData("Production", "")]
    [InlineData(null, "   ")]
    public async Task MissingPayerKey_Returns500WithoutAPostback(string environment, string payerKey)
    {
        using var host = new FundingTestHost();
        host.Settings.Environment = environment;
        host.Settings.Funding.PayerKey = payerKey;

        var result = await host.Post(Payment("NOKEY"));

        ((StatusCodeResult)result).StatusCode.Should().Be(500);
        host.Handler.Calls.Should().Be(0);
        host.Stored().Should().BeEmpty();
        host.Logger.Verify(x => x.LogError("Funding payer key is required when a receiver is set"), Times.Once);
        host.Month().RaisedPence.Should().Be(0);
    }

    private static string Payment(string label)
    {
        return FundingTestHost.Payment(FundingTestHost.Txn(label), "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate);
    }

    private Task<IActionResult> Post(string receiver, string body)
    {
        return Post(receiver, new MemoryStream(Encoding.Latin1.GetBytes(body)));
    }

    private async Task<IActionResult> Post(string receiver, Stream body)
    {
        var settings = new AppSettings { Funding = new AppSettings.FundingConfig { Receiver = receiver, PayerKey = "test-payer-key" } };
        var service = new FundingService(_context.Object, _verifier.Object, _indexes.Object, settings, new FixedClock(DateTime.UnixEpoch), _logger.Object);
        var http = new DefaultHttpContext { Request = { Body = body } };
        var controller = new FundingController(service, _logger.Object) { ControllerContext = new ControllerContext { HttpContext = http } };
        return await controller.ReceiveIpn();
    }

    private void AssertUntouched()
    {
        _logger.VerifyNoOtherCalls();
        _indexes.VerifyNoOtherCalls();
        _context.VerifyNoOtherCalls();
        _verifier.VerifyNoOtherCalls();
    }
}
