using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public sealed class FundingIpnEdgeTests : IDisposable
{
    private readonly FundingTestHost _host = new();

    public void Dispose()
    {
        _host.Dispose();
    }

    [Fact]
    public async Task NoConfig_StoresNothingAndReturnsTheDefaultTarget()
    {
        _host.Settings.Funding = null;

        var result = await _host.Post(
            FundingTestHost.Payment(FundingTestHost.Txn("NONE"), "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate)
        );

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

        await _host.Post(FundingTestHost.Payment(FundingTestHost.Txn("SBX"), "Completed", "10.00", "0.00", "GBP", "PAYER1", FundingTestHost.DecemberDate));

        _host.Handler.RequestUri.Should().Be(new System.Uri(PaypalIpnVerifier.SandboxUrl));
        _host.Month().RaisedPence.Should().Be(1000);
    }

    [Fact]
    public async Task PendingThenCompleted_CountsOnce()
    {
        await _host.Post(FundingTestHost.Payment(FundingTestHost.Txn("ECHECK"), "Pending", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate));
        await _host.Post(FundingTestHost.Payment(FundingTestHost.Txn("ECHECK"), "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate));

        _host.Stored().Should().HaveCount(2);
        _host.Stored().Select(x => x.Status).Should().BeEquivalentTo("Pending", "Completed");
        _host.Month().RaisedPence.Should().Be(950);
        _host.Month().PayerCount.Should().Be(1);
    }

    [Fact]
    public async Task PendingAlone_CountsZero()
    {
        await _host.Post(FundingTestHost.Payment(FundingTestHost.Txn("WAIT"), "Pending", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate));

        _host.Stored().Single().Status.Should().Be("Pending");
        _host.Handler.Calls.Should().Be(1);
        _host.Month().RaisedPence.Should().Be(0);
        _host.Month().PayerCount.Should().Be(0);
    }

    [Fact]
    public async Task ConcurrentInsertsOfTheSameMessage_CountOnce()
    {
        _host.Handler.Delay = TimeSpan.FromMilliseconds(200);
        var body = FundingTestHost.Payment(FundingTestHost.Txn("RACE"), "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate);

        await Task.WhenAll(_host.Post(body), _host.Post(body));

        _host.Stored().Should().ContainSingle();
        _host.Month().RaisedPence.Should().Be(950);
    }

    [Fact]
    public async Task UnparsedPaymentDate_IsCountedAtReceivedTime()
    {
        await _host.Post(FundingTestHost.Payment(FundingTestHost.Txn("ZONE"), "Completed", "10.00", "0.50", "GBP", "PAYER1", "12:00:00 Jan 15, 2024 GMT"));

        var stored = _host.Stored().Single();
        stored.LondonMonth.Should().Be("2024-12");
        stored.PaidAtUtc.Should().Be(new DateTime(2024, 12, 13, 12, 0, 0, DateTimeKind.Utc));
        _host.Month().RaisedPence.Should().Be(950);
        _host.Logger.Verify(
            x => x.LogWarning(It.Is<string>(message => message.Contains(FundingTestHost.Txn("ZONE")) && message.Contains("payment_date"))),
            Times.Once
        );
    }
}
