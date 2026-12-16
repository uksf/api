using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Threading.Tasks;
using AspNet.Security.OpenId;
using AspNet.Security.OpenId.Steam;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class SteamAccountLinkHttpTests
{
    private const string SteamId = "76561198000000001";
    private const string OtherSteamId = "76561198000000002";
    private const string ApiUrl = "https://api.uk-sf.co.uk";
    private const string WebUrl = "https://uk-sf.co.uk";
    private const string AllowedOrigin = "https://new.uk-sf.co.uk";

    [Fact]
    public async Task A_generic_confirmation_code_does_not_link_steam()
    {
        var accountId = ObjectId.GenerateNewId().ToString();
        var codeId = ObjectId.GenerateNewId().ToString();
        await using var host = await Start();
        await Accounts(host).InsertOneAsync(new DomainAccount { Id = accountId, Email = "owner@uksf.test" });
        await host.Database.GetCollection<DomainConfirmationCode>("confirmationCodes")
                  .InsertOneAsync(new DomainConfirmationCode { Id = codeId, Value = SteamId });

        var response = await host.As(accountId, Permissions.Member).PostAsJsonAsync($"/steamcode/{SteamId}", new { code = codeId });
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        (await StoredSteam(host, accountId)).Should().BeNull();
        (await host.Database.GetCollection<DomainConfirmationCode>("confirmationCodes").Find(x => x.Id == codeId).SingleAsync()).Value.Should().Be(SteamId);
    }

    [Theory]
    [InlineData("/steamconnection")]
    [InlineData("/steamconnection/application")]
    public async Task Unsafe_old_starts_do_not_challenge_steam(string path)
    {
        await using var host = await Start();
        var response = await host.Anonymous().GetAsync(path);
        var location = response.Headers.Location?.ToString() ?? "";

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"{path} returned {(int)response.StatusCode} {location}");
        location.Should().NotContain("steamcommunity.com", path);
    }

    [Fact]
    public async Task Start_requires_authentication_and_an_allowlisted_origin()
    {
        await using var host = await Start();
        var anonymous = await host.Anonymous().PostAsJsonAsync("/steamconnection/start", new { returnOrigin = AllowedOrigin, application = false });
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized, await anonymous.Content.ReadAsStringAsync());

        var accountId = ObjectId.GenerateNewId().ToString();
        var rejected = await host.As(accountId).PostAsJsonAsync("/steamconnection/start", new { returnOrigin = "https://evil.example", application = false });
        var body = await rejected.Content.ReadAsStringAsync();
        rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        body.Should().NotContain("steamcommunity.com");
        body.Should().NotContain(accountId);
    }

    [Theory]
    [InlineData(false, "/profile")]
    [InlineData(true, "/application")]
    public async Task Verified_callback_links_only_the_starting_account_once(bool application, string page)
    {
        var owner = ObjectId.GenerateNewId().ToString();
        var other = ObjectId.GenerateNewId().ToString();
        await using var host = await Start();
        await Accounts(host).InsertManyAsync([new DomainAccount { Id = owner }, new DomainAccount { Id = other }]);

        var (token, secret) = await StartedToken(host, owner, application);
        token.Should().NotContain(".");
        token.Should().NotContain(owner);

        var challenge = await Challenge(host, token, secret);
        var location = challenge.Headers.Location?.ToString() ?? await challenge.Content.ReadAsStringAsync();
        challenge.StatusCode.Should().Be(HttpStatusCode.Redirect, location);
        challenge.Headers.Location.Host.Should().Be("steamcommunity.com");
        location.Should().NotContain(owner);
        location.Should().NotContain("Bearer");

        var returnPath = application ? "success/application" : "success";
        await Verify(host, token, returnPath, secret);

        var success = await host.Anonymous().GetAsync($"/steamconnection/{returnPath}/{token}?validation={token}&steamid={SteamId}");
        success.Headers.Location.Should().Be(new Uri($"{AllowedOrigin}{page}?validation={token}&steamid={SteamId}"));

        var stolen = await host.As(other).PostAsJsonAsync($"/steamcode/{SteamId}", new { code = token });
        stolen.StatusCode.Should().Be(HttpStatusCode.BadRequest, await stolen.Content.ReadAsStringAsync());
        (await StoredSteam(host, owner)).Should().BeNull();
        (await StoredSteam(host, other)).Should().BeNull();

        var wrongId = await host.As(owner).PostAsJsonAsync($"/steamcode/{OtherSteamId}", new { code = token });
        wrongId.StatusCode.Should().Be(HttpStatusCode.BadRequest, await wrongId.Content.ReadAsStringAsync());
        (await StoredSteam(host, owner)).Should().BeNull();

        var linked = await host.As(owner).PostAsJsonAsync($"/steamcode/{SteamId}", new { code = token });
        linked.StatusCode.Should().Be(HttpStatusCode.OK, await linked.Content.ReadAsStringAsync());
        (await StoredSteam(host, owner)).Should().Be(SteamId);

        var again = await host.As(owner).PostAsJsonAsync($"/steamcode/{SteamId}", new { code = token });
        again.StatusCode.Should().Be(HttpStatusCode.BadRequest, await again.Content.ReadAsStringAsync());
        (await StoredSteam(host, owner)).Should().Be(SteamId);
    }

    [Fact]
    public async Task An_unverified_token_and_a_callback_without_a_transaction_do_not_link()
    {
        var accountId = ObjectId.GenerateNewId().ToString();
        await using var host = await Start();
        await Accounts(host).InsertOneAsync(new DomainAccount { Id = accountId });
        var (token, _) = await StartedToken(host, accountId, false);

        var early = await host.As(accountId).PostAsJsonAsync($"/steamcode/{SteamId}", new { code = token });
        early.StatusCode.Should().Be(HttpStatusCode.BadRequest, await early.Content.ReadAsStringAsync());
        (await StoredSteam(host, accountId)).Should().BeNull();

        var context = Ticket(host, "https://api.uk-sf.co.uk/steamconnection/success/missing");
        await host.Services.GetRequiredService<IOptionsMonitor<SteamAuthenticationOptions>>().Get("Steam").Events.TicketReceived(context);
        context.ReturnUri.Should().Be("https://api.uk-sf.co.uk/steamconnection/success/missing");
        (await host.Database.GetCollection<DomainConfirmationCode>("confirmationCodes").CountDocumentsAsync(FilterDefinition<DomainConfirmationCode>.Empty))
            .Should()
            .Be(0);
    }

    [Fact]
    public async Task A_verified_code_is_single_use_under_concurrent_consume()
    {
        var accountId = ObjectId.GenerateNewId().ToString();
        await using var host = await Start();
        await Accounts(host).InsertOneAsync(new DomainAccount { Id = accountId });
        var (token, secret) = await StartedToken(host, accountId, false);
        await Verify(host, token, "success", secret);

        var first = host.As(accountId).PostAsJsonAsync($"/steamcode/{SteamId}", new { code = token });
        var second = host.As(accountId).PostAsJsonAsync($"/steamcode/{SteamId}", new { code = token });
        var responses = await Task.WhenAll(first, second);
        var bodies = await Task.WhenAll(responses[0].Content.ReadAsStringAsync(), responses[1].Content.ReadAsStringAsync());

        var statuses = $"{(int)responses[0].StatusCode},{(int)responses[1].StatusCode} {string.Join(" | ", bodies)}";
        var oneLinked = responses[0].StatusCode == HttpStatusCode.OK ^ responses[1].StatusCode == HttpStatusCode.OK;
        oneLinked.Should().BeTrue(statuses);
        (responses[0].StatusCode == HttpStatusCode.BadRequest || responses[1].StatusCode == HttpStatusCode.BadRequest).Should().BeTrue(statuses);
        (await StoredSteam(host, accountId)).Should().Be(SteamId);
    }

    [Fact]
    public async Task A_link_expires_after_ten_minutes()
    {
        var accountId = ObjectId.GenerateNewId().ToString();
        var clock = new SteamAccountLinkClock(new DateTime(2026, 8, 14, 12, 0, 0, DateTimeKind.Utc));
        await using var host = await Start(clock);
        await Accounts(host).InsertOneAsync(new DomainAccount { Id = accountId });
        var (token, secret) = await StartedToken(host, accountId, false);
        await Verify(host, token, "success", secret);
        clock.Utc = clock.Utc.AddMinutes(10).AddSeconds(1);

        var challenge = await Challenge(host, token, secret);
        (challenge.Headers.Location?.Host ?? "").Should().NotBe("steamcommunity.com");
        var response = await host.As(accountId).PostAsJsonAsync($"/steamcode/{SteamId}", new { code = token });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await StoredSteam(host, accountId)).Should().BeNull();
    }

    private static async Task<(string Token, string Secret)> StartedToken(ApiHost host, string accountId, bool application)
    {
        var response = await host.As(accountId).PostAsJsonAsync("/steamconnection/start", new { returnOrigin = AllowedOrigin, application });
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var url = (await response.Content.ReadFromJsonAsync<ChallengeUrl>()).Url;
        var token = url.Split('/')[^1];
        url.Should().Be($"{ApiUrl}/steamconnection/challenge/{token}");
        url.Should().NotContain("Bearer");
        url.Should().NotContain(accountId);
        var cookieName = SteamLinkService.BrowserCookieName(token);
        var secret = response.Headers.GetValues("Set-Cookie")
                             .Select(x => x.Split(';', 2)[0])
                             .First(x => x.StartsWith(cookieName + "=", StringComparison.Ordinal))
                             .Split('=', 2)[1];
        secret.Should().NotBeNullOrEmpty(body);
        body.Should().NotContain(secret);
        secret.Should().NotBe(token);
        return (token, secret);
    }

    private static async Task<HttpResponseMessage> Challenge(ApiHost host, string token, string secret)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/steamconnection/challenge/{token}");
        request.Headers.TryAddWithoutValidation("Cookie", $"{SteamLinkService.BrowserCookieName(token)}={secret}");
        return await host.Anonymous().SendAsync(request);
    }

    private static async Task Verify(ApiHost host, string token, string returnPath, string secret)
    {
        var context = Ticket(host, $"{ApiUrl}/steamconnection/{returnPath}/{token}", token, secret);
        await host.Services.GetRequiredService<IOptionsMonitor<SteamAuthenticationOptions>>().Get("Steam").Events.TicketReceived(context);
        context.ReturnUri.Should().Be($"{ApiUrl}/steamconnection/{returnPath}/{token}?validation={token}&steamid={SteamId}");
        (await host.Database.GetCollection<DomainConfirmationCode>("confirmationCodes").CountDocumentsAsync(FilterDefinition<DomainConfirmationCode>.Empty))
            .Should()
            .Be(0);
    }

    private static TicketReceivedContext Ticket(ApiHost host, string returnUri, string token = null, string secret = null)
    {
        var options = host.Services.GetRequiredService<IOptionsMonitor<SteamAuthenticationOptions>>().Get("Steam");
        var http = new DefaultHttpContext { RequestServices = host.Services };
        if (secret is not null)
        {
            http.Request.Headers.Cookie = $"{SteamLinkService.BrowserCookieName(token)}={secret}";
        }

        var principal = new ClaimsPrincipal(
            new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, $"https://steamcommunity.com/openid/id/{SteamId}")], "Steam")
        );
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties(), "Steam");
        var scheme = new AuthenticationScheme("Steam", "Steam", typeof(SteamAuthenticationHandler));
        return new TicketReceivedContext(http, scheme, options, ticket) { ReturnUri = returnUri };
    }

    private static async Task<ApiHost> Start(SteamAccountLinkClock clock = null)
    {
        return await ApiHost.Start(services =>
            {
                if (clock is not null)
                {
                    ApiHost.Replace(services, (IClock)clock);
                }

                ApiHost.Replace(
                    services,
                    Options.Create(
                        new AppSettings
                        {
                            WebUrl = WebUrl,
                            RedirectUrl = WebUrl,
                            RedirectApiUrl = ApiUrl,
                            Web = new AppSettings.WebConfig { AllowedOrigins = [AllowedOrigin] }
                        }
                    )
                );
                services.AddSingleton(new ConnectOriginStore(TimeProvider.System));
                services.AddSingleton<IConfirmationCodeContext, ConfirmationCodeContext>();
                services.AddSingleton<IConfirmationCodeService, ConfirmationCodeService>();
                var scheduler = services.AddMock<ISchedulerService>();
                scheduler.Setup(x => x.CreateAndScheduleJob(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<TimeSpan>(), It.IsAny<object[]>()))
                         .Returns(Task.CompletedTask);
                scheduler.Setup(x => x.Cancel(It.IsAny<Func<DomainScheduledJob, bool>>())).Returns(Task.CompletedTask);
                services.PostConfigure<SteamAuthenticationOptions>(
                    "Steam",
                    options =>
                    {
                        options.ConfigurationManager = new StaticConfigurationManager<OpenIdAuthenticationConfiguration>(
                            new OpenIdAuthenticationConfiguration { AuthenticationEndpoint = "https://steamcommunity.com/openid/login" }
                        );
                        options.UserInformationEndpoint = "";
                    }
                );
            }
        );
    }

    private static IMongoCollection<DomainAccount> Accounts(ApiHost host) => host.Database.GetCollection<DomainAccount>("accounts");

    private static async Task<string> StoredSteam(ApiHost host, string id) => (await Accounts(host).Find(x => x.Id == id).SingleAsync()).Steamname;

    private sealed class ChallengeUrl
    {
        public string Url { get; set; }
    }
}
