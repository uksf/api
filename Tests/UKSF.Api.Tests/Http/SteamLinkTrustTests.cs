using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Threading.Tasks;
using AspNet.Security.OpenId.Steam;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Services;
using UKSF.Api.Extensions;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public class SteamLinkTrustTests
{
    private const string SteamId = "76561198000000001";
    private const string Code = "507f1f77bcf86cd799439011";

    [Theory]
    [InlineData("/steamconnection/success")]
    [InlineData("/steamconnection/success/application")]
    public async Task Forged_id_does_not_mint_code(string path)
    {
        var codes = new Mock<IConfirmationCodeService>();
        await using var host = await ApiHost.Start(services =>
            {
                ApiHost.Replace(services, codes.Object);
                ApiHost.Replace(services, Options.Create(new AppSettings { RedirectUrl = "https://uk-sf.co.uk" }));
                services.AddSingleton(new ConnectOriginStore(TimeProvider.System));
            }
        );
        var response = await host.Anonymous().GetAsync($"{path}?id={SteamId}&returnOrigin=https://evil.example");
        var page = path.EndsWith("application") ? "application" : "profile";
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location.Should().Be(new Uri($"https://uk-sf.co.uk/{page}?steamid=fail"));
        codes.Verify(x => x.CreateConfirmationCode(It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData("/steamconnection/success")]
    [InlineData("/steamconnection/success/application")]
    public async Task Callback_only_passes_well_formed_values(string path)
    {
        var codes = new Mock<IConfirmationCodeService>();
        await using var host = await ApiHost.Start(services =>
            {
                ApiHost.Replace(services, codes.Object);
                ApiHost.Replace(services, Options.Create(new AppSettings { RedirectUrl = "https://uk-sf.co.uk" }));
                services.AddSingleton(new ConnectOriginStore(TimeProvider.System));
            }
        );
        var client = host.Anonymous();
        (await client.GetAsync($"{path}?validation={Code}&steamid={SteamId}")).Headers.Location.Query.Should().Be("?steamid=fail");
        (await client.GetAsync($"{path}?steamid={SteamId}")).Headers.Location.Query.Should().Be("?steamid=fail");
        (await client.GetAsync($"{path}?validation=invalid&steamid={SteamId}")).Headers.Location.Query.Should().Be("?steamid=fail");
        (await client.GetAsync($"{path}?validation={Code}&steamid=123")).Headers.Location.Query.Should().Be("?steamid=fail");
        codes.Verify(x => x.CreateConfirmationCode(It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("76561198000000002")]
    public async Task Forged_steam_id_without_a_matching_code_is_rejected(string storedId)
    {
        var codes = new Mock<IConfirmationCodeService>();
        codes.Setup(x => x.GetConfirmationCodeValue(Code)).ReturnsAsync(storedId);
        await using var host = await ApiHost.Start(services => ApiHost.Replace(services, codes.Object));
        var response = await host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member).PostAsJsonAsync($"/steamcode/{SteamId}", new { code = Code });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        codes.Verify(x => x.GetConfirmationCodeValue(Code), Times.Never);
    }

    [Fact]
    public async Task Verified_ticket_without_a_transaction_does_not_mint_a_code()
    {
        var codes = new Mock<IConfirmationCodeService>();
        var links = new Mock<ISteamLinkService>();
        links.Setup(x => x.Verify(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(false);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                                                          new Dictionary<string, string>
                                                          {
                                                              ["AppSettings:Secrets:TokenKey"] =
                                                                  "test-key-that-is-definitely-long-enough-for-hmac-sha-256-algorithm-minimum-128-bits!"
                                                          }
                                                      )
                                                      .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(codes.Object);
        services.AddSingleton(links.Object);
        services.AddUksfAuthentication(configuration);
        await using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptionsMonitor<SteamAuthenticationOptions>>().Get("Steam");
        var http = new DefaultHttpContext { RequestServices = provider };
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, $"https://steamcommunity.com/openid/id/{SteamId}")], "Steam")
        );
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties(), "Steam");
        var scheme = new AuthenticationScheme("Steam", "Steam", typeof(SteamAuthenticationHandler));
        var context = new TicketReceivedContext(http, scheme, options, ticket) { ReturnUri = "https://api.uk-sf.co.uk/steamconnection/success/transaction" };
        await options.Events.TicketReceived(context);
        context.ReturnUri.Should().Be("https://api.uk-sf.co.uk/steamconnection/success/transaction");
        codes.Verify(x => x.CreateConfirmationCode(It.IsAny<string>()), Times.Never);
    }
}
