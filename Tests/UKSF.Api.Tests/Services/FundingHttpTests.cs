using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using UKSF.Api.Tests.Http;
using Xunit;

namespace UKSF.Api.Tests.Services;

public sealed class FundingHttpTests
{
    private readonly PaypalPostbackHandler _handler = new();
    private readonly Mock<IUksfLogger> _logger = new();

    private readonly AppSettings _settings = new()
    {
        Funding = new AppSettings.FundingConfig { Receiver = FundingTestHost.Receiver, PayerKey = "test-payer-key" }
    };

    [Fact]
    public async Task FundingRequests_KeepTheirStatusAndBodyThroughTheRealMiddleware()
    {
        await using var host = await StartHost();
        using var member = host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member);
        using var anonymous = host.Anonymous();
        var configured = _settings.Funding;

        _settings.Funding = null;
        await AssertError(await member.GetAsync("/funding"), 404, "Funding is not configured");
        VerifyHttpErrors(Times.Never());

        _settings.Funding = configured;
        _handler.Exception = new HttpRequestException("postback down");
        var body = FundingTestHost.Payment(FundingTestHost.Txn("HTTP"), "Completed", "10.00", "0.50", "GBP", "PAYER1", FundingTestHost.DecemberDate);
        await AssertError(await PostIpn(anonymous, body), 500, "InternalServerError");
        _handler.Exception = null;
        (await PostIpn(anonymous, body)).StatusCode.Should().Be(HttpStatusCode.OK);

        host.ClearCommands();
        using var month = JsonDocument.Parse(await member.GetStringAsync("/funding"));
        month.RootElement.GetProperty("raisedPence").GetInt32().Should().Be(950);
        host.LastCommand("find", "fundingTransactions")["filter"].AsBsonDocument.Should().Equal(new BsonDocument("londonMonth", "2024-12"));

        await host.Database.GetCollection<BsonDocument>("fundingTransactions")
                  .InsertOneAsync(new BsonDocument { { "londonMonth", "2024-12" }, { "gross", "not a number" } });
        await AssertError(await member.GetAsync("/funding"), 503, "Funding month could not be read");
    }

    private Task<ApiHost> StartHost()
    {
        return ApiHost.Start(services =>
            {
                ApiHost.Replace(services, _logger.Object);
                ApiHost.Replace<IClock>(services, new FixedClock(new DateTime(2024, 12, 13, 12, 0, 0, DateTimeKind.Utc)));
                services.AddSingleton(_settings);
                services.AddSingleton<IFundingTransactionContext, FundingTransactionContext>();
                services.AddSingleton<IPaypalIpnVerifier>(new PaypalIpnVerifier(_handler));
                services.AddSingleton<FundingIndexReadiness>();
                services.AddSingleton<IFundingIndexes, FundingIndexes>();
                services.AddSingleton<IFundingService, FundingService>();
            }
        );
    }

    private static Task<HttpResponseMessage> PostIpn(HttpClient client, string body)
    {
        return client.PostAsync("/funding/ipn", new StringContent(body, Encoding.Latin1, "application/x-www-form-urlencoded"));
    }

    private static async Task AssertError(HttpResponseMessage response, int status, string error)
    {
        ((int)response.StatusCode).Should().Be(status);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("statusCode").GetInt32().Should().Be(status);
        json.RootElement.GetProperty("error").GetString().Should().Be(error);
    }

    private void VerifyHttpErrors(Times times)
    {
        _logger.Verify(
            x => x.LogHttpError(It.IsAny<Exception>(), It.IsAny<HttpContext>(), It.IsAny<HttpResponse>(), It.IsAny<string>(), It.IsAny<string>()),
            times
        );
    }
}
