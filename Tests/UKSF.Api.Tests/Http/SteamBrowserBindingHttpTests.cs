using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using AspNet.Security.OpenId;
using AspNet.Security.OpenId.Steam;
using FluentAssertions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class SteamBrowserBindingHttpTests
{
    private const string SteamId = "76561198000000001";
    private const string ApiUrl = "https://api.uk-sf.co.uk";
    private const string WebUrl = "https://uk-sf.co.uk";
    private const string AllowedOrigin = "https://new.uk-sf.co.uk";
    private const string Provider = "http://127.0.0.1/steam-fake/login";

    [Theory]
    [InlineData(false, "success", "profile")]
    [InlineData(true, "success/application", "application")]
    public async Task Wrong_session_does_not_verify_and_the_starting_session_completes_once(bool application, string returnPath, string page)
    {
        var owner = ObjectId.GenerateNewId().ToString();
        var provider = new LocalSteamProvider();
        await using var host = await Start(provider);
        await host.Database.GetCollection<DomainAccount>("accounts").InsertOneAsync(new DomainAccount { Id = owner, Email = "owner@uksf.test" });
        var starter = new Browser(host);
        var other = new Browser(host);

        var token = await starter.Start(host, owner, application);
        var stolen = await other.Finish(token, SteamId);
        var consume = await host.As(owner).PostAsJsonAsync($"/steamcode/{SteamId}", new { code = token });
        var consumeBody = await consume.Content.ReadAsStringAsync();

        stolen.Should().NotContain(Provider, stolen);
        stolen.Should().NotContain("validation=", stolen);
        stolen.Should().NotContain("steamcommunity.com", stolen);
        consume.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"{stolen} {consumeBody}");
        (await StoredSteam(host, owner)).Should().BeNull(stolen);
        provider.Calls.Should().BeEmpty(stolen);

        var stripped = await starter.Copy().FinishWithoutBinding(token, SteamId);
        var afterStrip = await host.As(owner).PostAsJsonAsync($"/steamcode/{SteamId}", new { code = token });
        provider.Calls.Should().Contain(x => x.Contains("check_authentication"), stripped);
        stripped.Should().NotContain($"validation={token}", stripped);
        afterStrip.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"{stripped} {await afterStrip.Content.ReadAsStringAsync()}");
        (await StoredSteam(host, owner)).Should().BeNull(stripped);
        provider.Hosts.Should().NotContain(x => x.Contains("steamcommunity.com") || x.Contains("steampowered.com"), provider.Transcript);

        var completed = await starter.Finish(token, SteamId);
        completed.Should().Contain($"validation={token}", completed);
        completed.Should().Contain($"steamid={SteamId}", completed);
        provider.Calls.Should().Contain(x => x.Contains("check_authentication"), provider.Transcript);

        var success = await starter.Get($"/steamconnection/{returnPath}/{token}?validation={token}&steamid={SteamId}");
        success.Headers.Location.Should().Be(new Uri($"{AllowedOrigin}/{page}?validation={token}&steamid={SteamId}"));

        var linked = await host.As(owner).PostAsJsonAsync($"/steamcode/{SteamId}", new { code = token });
        linked.StatusCode.Should().Be(HttpStatusCode.OK, await linked.Content.ReadAsStringAsync());
        (await StoredSteam(host, owner)).Should().Be(SteamId);
        var again = await host.As(owner).PostAsJsonAsync($"/steamcode/{SteamId}", new { code = token });
        again.StatusCode.Should().Be(HttpStatusCode.BadRequest, await again.Content.ReadAsStringAsync());
        (await StoredSteam(host, owner)).Should().Be(SteamId);
    }

    private static async Task<ApiHost> Start(LocalSteamProvider provider)
    {
        var host = await ApiHost.Start(services =>
            {
                ApiHost.Replace(
                    services,
                    Options.Create(
                        new AppSettings
                        {
                            WebUrl = WebUrl,
                            RedirectUrl = WebUrl,
                            RedirectApiUrl = ApiUrl,
                            Web = new AppSettings.WebConfig
                            {
                                AllowedOrigins = [AllowedOrigin]
                            }
                        }
                    )
                );
            }
        );
        var options = host.Services.GetRequiredService<IOptionsMonitor<SteamAuthenticationOptions>>().Get(SteamAuthenticationDefaults.AuthenticationScheme);
        options.Configuration = new OpenIdAuthenticationConfiguration { AuthenticationEndpoint = Provider };
        options.ConfigurationManager = new StaticConfigurationManager<OpenIdAuthenticationConfiguration>(options.Configuration);
        options.Backchannel = new HttpClient(provider);
        options.ApplicationKey = null;
        options.UserInformationEndpoint = "";
        return host;
    }

    private static async Task<string> StoredSteam(ApiHost host, string id) =>
        (await host.Database.GetCollection<DomainAccount>("accounts").Find(x => x.Id == id).SingleAsync()).Steamname;

    private sealed class Browser
    {
        private readonly Dictionary<string, string> _cookies = new();
        private readonly Dictionary<string, string> _setCookies = new();
        private readonly HttpClient _client;

        public Browser(ApiHost host) : this(host.Anonymous()) { }

        private Browser(HttpClient client)
        {
            _client = client;
        }

        public async Task<string> Start(ApiHost host, string accountId, bool application)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/steamconnection/start")
            {
                Content = JsonContent.Create(new { returnOrigin = AllowedOrigin, application })
            };
            request.Headers.Authorization = host.As(accountId).DefaultRequestHeaders.Authorization;
            var response = await Send(request);
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            var url = (await response.Content.ReadFromJsonAsync<ChallengeUrl>()).Url;
            var token = url.Split('/')[^1];
            url.Should().Be($"{ApiUrl}/steamconnection/challenge/{token}");
            url.Should().NotContain(accountId);
            var secret = Cookie(SteamLinkService.BrowserCookieName(token));
            secret.Should().NotBeNullOrEmpty(body);
            secret.Should().NotBe(token);
            body.Should().NotContain(secret);
            url.Should().NotContain(secret);
            SetCookie(SteamLinkService.BrowserCookieName(token)).ToLowerInvariant().Should().Contain("httponly").And.Contain("samesite=lax");
            return token;
        }

        public Browser Copy()
        {
            var copy = new Browser(_client);
            foreach (var (name, value) in _cookies)
            {
                copy._cookies[name] = value;
            }

            return copy;
        }

        public async Task<string> FinishWithoutBinding(string token, string steamId)
        {
            var challenge = await Send(new HttpRequestMessage(HttpMethod.Get, $"/steamconnection/challenge/{token}"));
            var location = challenge.Headers.Location?.ToString() ?? "";
            if (challenge.StatusCode != HttpStatusCode.Redirect || !location.StartsWith(Provider, StringComparison.Ordinal))
            {
                return $"challenge {(int)challenge.StatusCode} {location} {await challenge.Content.ReadAsStringAsync()}";
            }

            _cookies.Remove(SteamLinkService.BrowserCookieName(token));
            var callback = await Send(new HttpRequestMessage(HttpMethod.Get, Callback(location, steamId)));
            return $"callback {(int)callback.StatusCode} {callback.Headers.Location} {await callback.Content.ReadAsStringAsync()}";
        }

        public async Task<string> Finish(string token, string steamId)
        {
            var challenge = await Send(new HttpRequestMessage(HttpMethod.Get, $"/steamconnection/challenge/{token}"));
            var location = challenge.Headers.Location?.ToString() ?? "";
            if (challenge.StatusCode != HttpStatusCode.Redirect || !location.StartsWith(Provider, StringComparison.Ordinal))
            {
                return $"challenge {(int)challenge.StatusCode} {location} {await challenge.Content.ReadAsStringAsync()}";
            }

            var callback = await Send(new HttpRequestMessage(HttpMethod.Get, Callback(location, steamId)));
            var callbackLocation = callback.Headers.Location?.ToString() ?? "";
            return $"callback {(int)callback.StatusCode} {callbackLocation} {await callback.Content.ReadAsStringAsync()}";
        }

        public Task<HttpResponseMessage> Get(string path) => Send(new HttpRequestMessage(HttpMethod.Get, path));

        private async Task<HttpResponseMessage> Send(HttpRequestMessage request)
        {
            if (_cookies.Count > 0)
            {
                request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", _cookies.Select(x => $"{x.Key}={x.Value}")));
            }

            var response = await _client.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
            {
                foreach (var value in values)
                {
                    var pair = value.Split(';', 2)[0];
                    var eq = pair.IndexOf('=');
                    if (eq <= 0)
                    {
                        continue;
                    }

                    var name = pair[..eq].Trim();
                    _setCookies[name] = value;
                    var cookie = pair[(eq + 1)..].Trim();
                    if (cookie.Length == 0)
                    {
                        _cookies.Remove(name);
                    }
                    else
                    {
                        _cookies[name] = cookie;
                    }
                }
            }

            return response;
        }

        private string Cookie(string name) => _cookies.TryGetValue(name, out var value) ? value : null;

        private string SetCookie(string name) => _setCookies.TryGetValue(name, out var value) ? value : "";

        private static string Callback(string redirect, string steamId)
        {
            var query = QueryHelpers.ParseQuery(new Uri(redirect).Query);
            var returnTo = query["openid.return_to"].ToString();
            var state = QueryHelpers.ParseQuery(new Uri(returnTo).Query)["state"].ToString();
            var claimed = $"https://steamcommunity.com/openid/id/{steamId}";
            return QueryHelpers.AddQueryString(
                "/signin-steam",
                new Dictionary<string, string>
                {
                    ["state"] = state,
                    ["openid.ns"] = "http://specs.openid.net/auth/2.0",
                    ["openid.mode"] = "id_res",
                    ["openid.claimed_id"] = claimed,
                    ["openid.identity"] = claimed,
                    ["openid.return_to"] = returnTo
                }
            );
        }
    }

    private sealed class ChallengeUrl
    {
        public string Url { get; set; }
    }

    private sealed class LocalSteamProvider : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        public List<string> Hosts { get; } = [];
        public string Transcript => string.Join(" | ", Calls);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri?.ToString() ?? "";
            Hosts.Add(request.RequestUri?.Host ?? "");
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add($"{request.Method} {address} {body}");
            if (address.Contains("steamcommunity.com", StringComparison.OrdinalIgnoreCase) ||
                address.Contains("steampowered.com", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"external provider request {address}");
            }

            if (!body.Contains("check_authentication", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"unexpected provider request {address} {body}");
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("is_valid:true\n") };
        }
    }
}
