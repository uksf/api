using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Extensions;
using UKSF.Api.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class FundingStartupTests
{
    [Fact]
    public async Task StartAsync_CreatesUniqueTxnIndexWithoutAPost()
    {
        using var runner = TestMongo.Start();
        var database = new MongoClient(runner.ConnectionString).GetDatabase("funding-indexes");
        var logger = new Mock<IUksfLogger>();

        var settings = new AppSettings { Funding = new AppSettings.FundingConfig { Receiver = "donate@uksf.uk" } };
        var fundingIndexes = new FundingIndexes(database, logger.Object, new FundingIndexReadiness(), settings);
        await fundingIndexes.StartAsync(CancellationToken.None);
        fundingIndexes.Ready.Should().BeTrue();

        var collection = database.GetCollection<DomainFundingTransaction>(FundingTransactionContext.CollectionName);
        var indexes = await (await collection.Indexes.ListAsync()).ToListAsync();
        var txn = indexes.Single(index => index["name"].AsString == "ix_txnId_status");
        txn["unique"].AsBoolean.Should().BeTrue();
        var keys = txn["key"].AsBsonDocument;
        keys.Names.Should().Equal("txnId", "status");
        keys["txnId"].ToInt32().Should().Be(1);
        keys["status"].ToInt32().Should().Be(1);
        indexes.Single(index => index["name"].AsString == "ix_londonMonth")["key"].AsBsonDocument.Names.Should().Equal("londonMonth");
        (await collection.CountDocumentsAsync(FilterDefinition<DomainFundingTransaction>.Empty)).Should().Be(0);
        logger.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task NoReceiver_StartsIndexesWithoutDatabaseOrLog(string receiver)
    {
        await AssertIndexStartIsUntouched(new AppSettings.FundingConfig { Receiver = receiver });
    }

    [Fact]
    public async Task NoFundingSection_StartsIndexesWithoutDatabaseOrLog()
    {
        await AssertIndexStartIsUntouched(null);
    }

    [Fact]
    public void FundingService_IsASingletonSoAllRequestsShareThePostbackCap()
    {
        DependencyInjectionTests.RealRegistrations.Single(x => x.ServiceType == typeof(IFundingService)).Lifetime.Should().Be(ServiceLifetime.Singleton);
    }

    [Fact]
    public void DefaultVerification_IsUnavailable()
    {
        default(PaypalIpnVerification).Should().Be(PaypalIpnVerification.Unavailable);
    }

    [Fact]
    public void FundingStartupServices_AreHosted()
    {
        var hosted = DependencyInjectionTests.RealRegistrations.Where(x => x.ServiceType == typeof(IHostedService)).Select(x => x.ImplementationType).ToList();

        hosted.Should().Contain(typeof(FundingIndexes));
        hosted.Should().Contain(typeof(FundingConfigurationGuard));
    }

    [Fact]
    public async Task SandboxInProduction_RefusesToStart()
    {
        var act = () => StartGuard(
            "Production",
            new AppSettings.FundingConfig
            {
                Receiver = "donate@uksf.uk",
                Sandbox = true,
                PayerKey = "test-payer-key"
            }
        );

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Funding sandbox cannot run in Production");
    }

    [Theory]
    [InlineData("Production", false)]
    [InlineData("Development", true)]
    [InlineData(null, true)]
    public async Task AllowedSandboxSettings_StartSilently(string environment, bool sandbox)
    {
        var logger = await StartGuard(
            environment,
            new AppSettings.FundingConfig
            {
                Receiver = "donate@uksf.uk",
                Sandbox = sandbox,
                PayerKey = "test-payer-key"
            }
        );

        logger.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task NoFundingSectionInProduction_StartsSilently()
    {
        var logger = await StartGuard("Production", null);

        logger.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task NoReceiverInProduction_StartsSilently(string receiver)
    {
        var logger = await StartGuard("Production", new AppSettings.FundingConfig { Receiver = receiver, Sandbox = true });

        logger.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Production", null)]
    [InlineData("Production", "")]
    [InlineData("Development", "   ")]
    [InlineData(null, null)]
    public async Task ReceiverWithoutAPayerKey_StartsAndLogsAnError(string environment, string payerKey)
    {
        var logger = await StartGuard(environment, new AppSettings.FundingConfig { Receiver = "donate@uksf.uk", PayerKey = payerKey });

        logger.Verify(x => x.LogError("Funding payer key is required when a receiver is set"), Times.Once);
        logger.VerifyNoOtherCalls();
    }

    [Fact]
    public void Verifier_DisablesAutoRedirect()
    {
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = true };

        _ = new PaypalIpnVerifier(handler);

        handler.AllowAutoRedirect.Should().BeFalse();
    }

    [Fact]
    public async Task AnonymousPost_Returns200_AndAnonymousGet_Returns401()
    {
        var funding = new Mock<IFundingService>();
        funding.Setup(x => x.Receive(It.IsAny<string>())).ReturnsAsync(FundingIpnOutcome.Ignored);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string>
            {
                ["AppSettings:Secrets:TokenKey"] = "test-key-that-is-definitely-long-enough-for-hmac-sha-256-algorithm-minimum-128-bits!"
            }
        );
        builder.Services.AddUksfAuthentication(builder.Configuration);
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(FundingController).Assembly);
        builder.Services.AddSingleton(funding.Object);
        builder.Services.AddSingleton(new Mock<IUksfLogger>().Object);
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        var client = app.GetTestClient();

        var post = await client.PostAsync("/funding/ipn", new StringContent("ping", Encoding.Latin1, "application/x-www-form-urlencoded"));
        var get = await client.GetAsync("/funding");

        post.StatusCode.Should().Be(HttpStatusCode.OK);
        funding.Verify(x => x.Receive(It.IsAny<string>()), Times.Once);
        get.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        funding.Verify(x => x.CurrentMonth(), Times.Never);
        client.Dispose();
    }

    private static async Task AssertIndexStartIsUntouched(AppSettings.FundingConfig funding)
    {
        var database = new Mock<IMongoDatabase>();
        var logger = new Mock<IUksfLogger>();
        var indexes = new FundingIndexes(database.Object, logger.Object, new FundingIndexReadiness(), new AppSettings { Funding = funding });

        await indexes.StartAsync(CancellationToken.None);

        database.VerifyNoOtherCalls();
        logger.VerifyNoOtherCalls();
    }

    private static async Task<Mock<IUksfLogger>> StartGuard(string environment, AppSettings.FundingConfig funding)
    {
        var logger = new Mock<IUksfLogger>();
        var guard = new FundingConfigurationGuard(new AppSettings { Environment = environment, Funding = funding }, logger.Object);
        await guard.StartAsync(CancellationToken.None);
        return logger;
    }
}
