using System;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public class SteamConnectionOriginTests
{
    [Theory]
    [InlineData("https://new.uk-sf.co.uk", false, "https://new.uk-sf.co.uk/profile?steamid=fail")]
    [InlineData("https://evil.uk-sf.co.uk", false, "https://uk-sf.co.uk/profile?steamid=fail")]
    [InlineData("", false, "https://uk-sf.co.uk/profile?steamid=fail")]
    [InlineData("https://new.uk-sf.co.uk", true, "https://uk-sf.co.uk/profile?steamid=fail")]
    public async Task CallbackUsesOnlyItsValidatedTransaction(string requestedOrigin, bool tamper, string expected)
    {
        var settings = new AppSettings
        {
            WebUrl = "https://uk-sf.co.uk",
            RedirectUrl = "https://uk-sf.co.uk",
            RedirectApiUrl = "https://api.uk-sf.co.uk",
            Web = new AppSettings.WebConfig { AllowedOrigins = ["https://new.uk-sf.co.uk"] }
        };
        var controller =
            new SteamConnectionController(Mock.Of<IConfirmationCodeService>(), Options.Create(settings), new ConnectOriginStore(TimeProvider.System))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
        controller.Request.QueryString = QueryString.Create("returnOrigin", requestedOrigin);
        var challenge = controller.Get().Should().BeOfType<ChallengeResult>().Subject;
        var token = challenge.Properties.RedirectUri.Split('/')[^1];
        controller.Request.Headers.Cookie = controller.Response.Headers.SetCookie.ToString().Split(';')[0];
        controller.Request.QueryString = QueryString.Create("returnOrigin", "https://evil.uk-sf.co.uk");

        var redirect = (RedirectResult)await controller.Success(null, tamper ? token + "x" : token);

        redirect.Url.Should().Be(expected);
    }

    [Fact]
    public async Task ApplicationFlowReturnsToSelectedOrigin()
    {
        var settings = new AppSettings
        {
            WebUrl = "https://uk-sf.co.uk",
            RedirectApiUrl = "https://api.uk-sf.co.uk",
            Web = new AppSettings.WebConfig { AllowedOrigins = ["https://new.uk-sf.co.uk"] }
        };
        var controller =
            new SteamConnectionController(Mock.Of<IConfirmationCodeService>(), Options.Create(settings), new ConnectOriginStore(TimeProvider.System))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
        controller.Request.QueryString = QueryString.Create("returnOrigin", "https://new.uk-sf.co.uk");
        var challenge = (ChallengeResult)controller.GetFromApplication();
        var token = challenge.Properties.RedirectUri.Split('/')[^1];
        controller.Request.Headers.Cookie = controller.Response.Headers.SetCookie.ToString().Split(';')[0];

        ((RedirectResult)await controller.SuccessFromApplication(null, token)).Url.Should().Be("https://new.uk-sf.co.uk/application?steamid=fail");
    }

    [Fact]
    public async Task LegacyFlowKeepsItsConfiguredRedirect()
    {
        var settings = new AppSettings
        {
            WebUrl = "https://uk-sf.co.uk",
            RedirectUrl = "https://legacy.uk-sf.co.uk",
            RedirectApiUrl = "https://api.uk-sf.co.uk"
        };
        var controller =
            new SteamConnectionController(Mock.Of<IConfirmationCodeService>(), Options.Create(settings), new ConnectOriginStore(TimeProvider.System))
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
        ((ChallengeResult)controller.Get()).Properties.RedirectUri.Should().Be("https://api.uk-sf.co.uk/steamconnection/success");
        ((RedirectResult)await controller.Success(null)).Url.Should().Be("https://legacy.uk-sf.co.uk/profile?steamid=fail");
    }
}
