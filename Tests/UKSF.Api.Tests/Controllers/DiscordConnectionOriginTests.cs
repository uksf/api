using System;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public class DiscordConnectionOriginTests
{
    [Theory]
    [InlineData("https://new.uk-sf.co.uk", false, "https://new.uk-sf.co.uk/profile?discordid=fail")]
    [InlineData("https://evil.uk-sf.co.uk", false, "https://uk-sf.co.uk/profile?discordid=fail")]
    [InlineData("", false, "https://uk-sf.co.uk/profile?discordid=fail")]
    [InlineData("https://new.uk-sf.co.uk", true, "https://uk-sf.co.uk/profile?discordid=fail")]
    public async Task CallbackUsesOnlyItsValidatedTransaction(string requestedOrigin, bool tamper, string expected)
    {
        var settings = new AppSettings
        {
            WebUrl = "https://uk-sf.co.uk",
            RedirectUrl = "https://uk-sf.co.uk",
            RedirectApiUrl = "https://api.uk-sf.co.uk",
            Secrets = new AppSettings.SecretsConfig { Discord = new AppSettings.SecretsConfig.DiscordConfig { ClientId = "client" } },
            Web = new AppSettings.WebConfig { AllowedOrigins = ["https://new.uk-sf.co.uk"] }
        };
        var controller =
            new DiscordConnectionController(
                Mock.Of<IConfirmationCodeService>(),
                Mock.Of<IVariablesService>(),
                Mock.Of<IUksfLogger>(),
                Options.Create(settings),
                new ConnectOriginStore(TimeProvider.System)
            ) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        controller.Request.QueryString = QueryString.Create("returnOrigin", requestedOrigin);
        var redirect = (RedirectResult)controller.Get();
        var state = QueryHelpers.ParseQuery(new Uri(redirect.Url).Query)["state"].ToString();
        controller.Request.Headers.Cookie = controller.Response.Headers.SetCookie.ToString().Split(';')[0];
        controller.Request.QueryString = QueryString.Create("returnOrigin", "https://evil.uk-sf.co.uk");

        var result = (RedirectResult)await controller.Success(null, tamper ? state + "x" : state);

        result.Url.Should().Be(expected);
    }

    [Fact]
    public async Task ApplicationFlowReturnsToSelectedOrigin()
    {
        var settings = new AppSettings
        {
            WebUrl = "https://uk-sf.co.uk",
            RedirectApiUrl = "https://api.uk-sf.co.uk",
            Secrets = new AppSettings.SecretsConfig { Discord = new AppSettings.SecretsConfig.DiscordConfig { ClientId = "client" } },
            Web = new AppSettings.WebConfig { AllowedOrigins = ["https://new.uk-sf.co.uk"] }
        };
        var controller =
            new DiscordConnectionController(
                Mock.Of<IConfirmationCodeService>(),
                Mock.Of<IVariablesService>(),
                Mock.Of<IUksfLogger>(),
                Options.Create(settings),
                new ConnectOriginStore(TimeProvider.System)
            ) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        controller.Request.QueryString = QueryString.Create("returnOrigin", "https://new.uk-sf.co.uk");
        var redirect = (RedirectResult)controller.GetFromApplication();
        var token = QueryHelpers.ParseQuery(new Uri(redirect.Url).Query)["state"].ToString();
        controller.Request.Headers.Cookie = controller.Response.Headers.SetCookie.ToString().Split(';')[0];

        ((RedirectResult)await controller.SuccessFromApplication(null, token)).Url.Should().Be("https://new.uk-sf.co.uk/application?discordid=fail");
    }

    [Fact]
    public async Task LegacyFlowKeepsItsConfiguredRedirect()
    {
        var settings = new AppSettings
        {
            WebUrl = "https://uk-sf.co.uk",
            RedirectUrl = "https://legacy.uk-sf.co.uk",
            RedirectApiUrl = "https://api.uk-sf.co.uk",
            Secrets = new AppSettings.SecretsConfig { Discord = new AppSettings.SecretsConfig.DiscordConfig { ClientId = "client" } }
        };
        var controller =
            new DiscordConnectionController(
                Mock.Of<IConfirmationCodeService>(),
                Mock.Of<IVariablesService>(),
                Mock.Of<IUksfLogger>(),
                Options.Create(settings),
                new ConnectOriginStore(TimeProvider.System)
            ) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        ((RedirectResult)controller.Get()).Url.Should().NotContain("&state=");
        ((RedirectResult)await controller.Success(null)).Url.Should().Be("https://legacy.uk-sf.co.uk/profile?discordid=fail");
    }
}
