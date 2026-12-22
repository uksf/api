using System;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class ConnectOriginStoreTests
{
    private readonly AppSettings _settings = new()
    {
        WebUrl = "https://uk-sf.co.uk", Web = new AppSettings.WebConfig { AllowedOrigins = ["https://new.uk-sf.co.uk"] }
    };

    [Fact]
    public void CapacityIsBounded()
    {
        var store = new ConnectOriginStore(TimeProvider.System, 1);
        store.Start(new DefaultHttpContext(), _settings, "steam", "https://new.uk-sf.co.uk");

        var act = () => store.Start(new DefaultHttpContext(), _settings, "steam", "https://new.uk-sf.co.uk");

        act.Should().Throw<UksfException>();
    }

    [Fact]
    public void TransactionIsSingleUse()
    {
        var store = new ConnectOriginStore(TimeProvider.System);
        var context = new DefaultHttpContext();
        var token = store.Start(context, _settings, "steam", "https://new.uk-sf.co.uk");
        context.Request.Headers.Cookie = context.Response.Headers.SetCookie.ToString().Split(';')[0];

        store.Take(context, _settings, "steam", token).Should().Be("https://new.uk-sf.co.uk");
        store.Take(context, _settings, "steam", token).Should().Be("https://uk-sf.co.uk");
    }

    [Fact]
    public void BlankWebUrlFallsBackToRedirectUrl()
    {
        var settings = new AppSettings { WebUrl = "", RedirectUrl = "http://localhost:4200" };
        var store = new ConnectOriginStore(TimeProvider.System);

        store.Take(new DefaultHttpContext(), settings, "discord", "unknown-token").Should().Be("http://localhost:4200");
    }

    [Fact]
    public void TransactionRequiresItsBrowserCookie()
    {
        var store = new ConnectOriginStore(TimeProvider.System);
        var token = store.Start(new DefaultHttpContext(), _settings, "discord", "https://new.uk-sf.co.uk");

        store.Take(new DefaultHttpContext(), _settings, "discord", token).Should().Be("https://uk-sf.co.uk");
    }

    [Fact]
    public void TransactionCannotCrossProviders()
    {
        var store = new ConnectOriginStore(TimeProvider.System);
        var context = new DefaultHttpContext();
        var token = store.Start(context, _settings, "steam", "https://new.uk-sf.co.uk");
        context.Request.Headers.Cookie = context.Response.Headers.SetCookie.ToString().Split(';')[0];

        store.Take(context, _settings, "discord", token).Should().Be("https://uk-sf.co.uk");
    }
}
