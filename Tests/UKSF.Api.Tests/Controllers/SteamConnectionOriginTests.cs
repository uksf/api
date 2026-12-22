using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using UKSF.Api.Controllers;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Exceptions;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public class SteamConnectionOriginTests
{
    [Fact]
    public void OldStartsAreRejected()
    {
        var controller = new SteamConnectionController(Options.Create(new AppSettings { RedirectUrl = "https://uk-sf.co.uk" }), null)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var profile = () => controller.Get();
        var application = () => controller.GetFromApplication();

        profile.Should().Throw<UksfException>().Which.StatusCode.Should().Be(400);
        application.Should().Throw<UksfException>().Which.StatusCode.Should().Be(400);
    }
}
