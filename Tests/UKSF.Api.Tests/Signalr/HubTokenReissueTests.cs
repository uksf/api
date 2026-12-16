using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Core.Signalr.Hubs;
using UKSF.Api.Extensions;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Signalr;

public class HubTokenReissueTests : IAsyncLifetime
{
    private readonly string _accountId = ObjectId.GenerateNewId().ToString();
    private readonly Mock<IAccountContext> _mockAccountContext = new();
    private readonly Mock<IHttpContextService> _mockHttpContextService = new();
    private readonly Mock<IPermissionsService> _mockPermissionsService = new();
    private WebApplication _app;
    private HttpClient _client;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string>
            {
                ["AppSettings:Secrets:TokenKey"] = "test-key-that-is-definitely-long-enough-for-hmac-sha-256-algorithm-minimum-128-bits!"
            }
        );
        builder.Services.AddUksfAuthentication(builder.Configuration);
        builder.Services.UseSignedFixtureRoles();
        builder.Services.AddAuthorization();
        builder.Services.AddSignalR();

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapHub<AccountHub>($"/hub/{AccountHub.EndPoint}");
        await _app.StartAsync();
        _client = _app.GetTestClient();

        var account = new DomainAccount { Id = _accountId, Email = "member@example.com" };
        _mockAccountContext.Setup(x => x.GetSingle(_accountId)).Returns(account);
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns(_accountId);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task Connect_WhenTheTokenIsReissuedAfterNegotiate_IsAcceptedForTheSameAccount()
    {
        var loginService = new LoginService(_mockAccountContext.Object, _mockPermissionsService.Object, _mockHttpContextService.Object);
        _mockPermissionsService.Setup(x => x.GrantPermissions(It.IsAny<DomainAccount>())).Returns(new HashSet<string> { Permissions.Member });
        var negotiateToken = loginService.RegenerateBearerToken().Token;
        _mockPermissionsService.Setup(x => x.GrantPermissions(It.IsAny<DomainAccount>()))
                               .Returns(new HashSet<string> { Permissions.Member, Permissions.Recruiter });
        var reissuedToken = loginService.RegenerateBearerToken().Token;
        reissuedToken.Should().NotBe(negotiateToken);

        var negotiate = await _client.PostAsync($"/hub/account/negotiate?negotiateVersion=1&access_token={negotiateToken}", null);
        negotiate.StatusCode.Should().Be(HttpStatusCode.OK);
        var connectionToken = JsonDocument.Parse(await negotiate.Content.ReadAsStringAsync()).RootElement.GetProperty("connectionToken").GetString();

        var connect = await _client.GetAsync($"/hub/account?id={connectionToken}&access_token={reissuedToken}");

        connect.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Connect_WithATokenForAnotherAccount_IsForbidden()
    {
        var loginService = new LoginService(_mockAccountContext.Object, _mockPermissionsService.Object, _mockHttpContextService.Object);
        _mockPermissionsService.Setup(x => x.GrantPermissions(It.IsAny<DomainAccount>())).Returns(new HashSet<string> { Permissions.Member });
        var negotiateToken = loginService.RegenerateBearerToken().Token;
        var otherId = ObjectId.GenerateNewId().ToString();
        _mockAccountContext.Setup(x => x.GetSingle(otherId)).Returns(new DomainAccount { Id = otherId, Email = "other@example.com" });
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns(otherId);
        var otherToken = loginService.RegenerateBearerToken().Token;

        var negotiate = await _client.PostAsync($"/hub/account/negotiate?negotiateVersion=1&access_token={negotiateToken}", null);
        var connectionToken = JsonDocument.Parse(await negotiate.Content.ReadAsStringAsync()).RootElement.GetProperty("connectionToken").GetString();

        var connect = await _client.GetAsync($"/hub/account?id={connectionToken}&access_token={otherToken}");

        connect.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
