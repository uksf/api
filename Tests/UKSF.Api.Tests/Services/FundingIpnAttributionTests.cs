using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public sealed class FundingIpnAttributionTests : IDisposable
{
    private const string PayerKey = "test-payer-key";
    private readonly FundingTestHost _host = new();

    public FundingIpnAttributionTests()
    {
        _host.Settings.Funding.PayerKey = PayerKey;
    }

    public void Dispose()
    {
        _host.Dispose();
    }

    [Theory]
    [InlineData("Refunded", "-10.00", "-0.50", 0, 0)]
    [InlineData("Reversed", "-10.00", "-0.50", 0, 0)]
    [InlineData("Canceled_Reversal", "10.00", "0.40", 1, 1910)]
    public async Task AdjustmentWithoutPayerId_CopiesHashedParentPayer(string status, string gross, string fee, int payers, int raisedPence)
    {
        await _host.Post(Pay("PAY"));
        await _host.Post(Pay(status == "Canceled_Reversal" ? "REV" : "ADJ", status, gross, fee, parent: "PAY", omitPayer: true));

        var stored = _host.Stored();
        var payment = stored.Single(x => x.TxnId == FundingTestHost.Txn("PAY"));
        var adjustment = stored.Single(x => x.Status == status);
        adjustment.PayerId.Should().Be(payment.PayerId);
        adjustment.PayerId.Should().Be(Hash("PAYER1"));
        adjustment.PayerId.Should().NotBe("PAYER1");
        var month = _host.Month();
        month.PayerCount.Should().Be(payers);
        month.RaisedPence.Should().Be(raisedPence);
        _host.Raw().Should().OnlyContain(document => !document.ToString().Contains("PAYER1"));
        _host.Logger.Verify(x => x.LogWarning("Funding IPN payer was not found on the parent"), Times.Never);
    }

    [Fact]
    public async Task RefundWithoutPayerIdAndUnknownParent_StoresNullPayerAndLogsOnce()
    {
        var result = await _host.Post(Pay("ORPHAN", "Refunded", "-10.00", "-0.50", parent: "MISSING", omitPayer: true));

        ((OkResult)result).StatusCode.Should().Be(200);
        var stored = _host.Stored().Single();
        stored.PayerId.Should().BeNull();
        stored.ParentTxnId.Should().Be(FundingTestHost.Txn("MISSING"));
        _host.Month().PayerCount.Should().Be(0);
        _host.Month().RaisedPence.Should().Be(-950);
        _host.Logger.Verify(x => x.LogWarning("Funding IPN payer was not found on the parent"), Times.Once);
    }

    [Fact]
    public async Task StoredPayerId_IsHmacAndPayerCountIsUnchanged()
    {
        await _host.Post(Pay("ONE"));
        await _host.Post(Pay("TWO"));

        var stored = _host.Stored();
        stored.Should().HaveCount(2);
        stored.Select(x => x.PayerId).Should().AllBeEquivalentTo(Hash("PAYER1"));
        _host.Month().PayerCount.Should().Be(1);
        _host.Month().RaisedPence.Should().Be(1900);
        _host.Raw().Should().OnlyContain(document => !document.ToString().Contains("PAYER1"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task MissingPayerKeyInProduction_StartsAndDoesNotLogTheKey(string payerKey)
    {
        var logger = new Mock<IUksfLogger>();
        var guard = new FundingConfigurationGuard(
            new AppSettings { Environment = "Production", Funding = new AppSettings.FundingConfig { PayerKey = payerKey } },
            logger.Object
        );

        var act = () => guard.StartAsync(CancellationToken.None);

        await act.Should().NotThrowAsync();
        logger.Verify(x => x.LogWarning(FundingConfigurationGuard.MissingPayerKey), Times.Once);
        logger.Verify(x => x.LogWarning(It.Is<string>(message => message.Contains("secret-payer-key"))), Times.Never);
    }

    [Fact]
    public async Task MissingPayerKeyOutsideProduction_StoresTheDefaultHash()
    {
        _host.Settings.Environment = "Development";
        _host.Settings.Funding.PayerKey = "   ";

        await _host.Post(Pay("DEF"));

        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes("uksf-funding-payer-dev"), Encoding.UTF8.GetBytes("PAYER1"));
        _host.Stored().Single().PayerId.Should().Be(Convert.ToHexString(hash).ToLowerInvariant());
        _host.Raw().Single().ToString().Should().NotContain("PAYER1");
        _host.Month().PayerCount.Should().Be(1);
        _host.Month().RaisedPence.Should().Be(950);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData(null)]
    public async Task MissingPayerKeyOutsideProduction_Starts(string environment)
    {
        var guard = new FundingConfigurationGuard(
            new AppSettings { Environment = environment, Funding = new AppSettings.FundingConfig { Sandbox = true } },
            new Mock<IUksfLogger>().Object
        );

        var act = () => guard.StartAsync(CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    private static string Pay(
        string label,
        string status = "Completed",
        string gross = "10.00",
        string fee = "0.50",
        string parent = null,
        bool omitPayer = false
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
            omitPayer: omitPayer
        );
    }

    private static string Hash(string payerId)
    {
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(PayerKey), Encoding.UTF8.GetBytes(payerId));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
