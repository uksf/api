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

        var fundingIndexes = new FundingIndexes(database, logger.Object, new FundingIndexReadiness());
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
        logger.Verify(x => x.LogError(It.IsAny<string>(), It.IsAny<Exception>()), Times.Never);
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
        var guard = new FundingConfigurationGuard(
            new AppSettings { Environment = "Production", Funding = new AppSettings.FundingConfig { Sandbox = true } },
            new Mock<IUksfLogger>().Object
        );

        var act = () => guard.StartAsync(CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(FundingConfigurationGuard.SandboxInProduction);
    }

    [Theory]
    [InlineData("Production", false)]
    [InlineData("Development", true)]
    [InlineData(null, true)]
    public async Task AllowedSandboxSettings_Start(string environment, bool sandbox)
    {
        var guard = new FundingConfigurationGuard(
            new AppSettings { Environment = environment, Funding = new AppSettings.FundingConfig { Sandbox = sandbox, PayerKey = "test-payer-key" } },
            new Mock<IUksfLogger>().Object
        );

        var act = () => guard.StartAsync(CancellationToken.None);

        await act.Should().NotThrowAsync();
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
}
