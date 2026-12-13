using System;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class ConnectOriginRedirectTests
{
    private static readonly AppSettings Settings = new()
    {
        WebUrl = "https://uk-sf.co.uk", Web = new AppSettings.WebConfig { AllowedOrigins = ["https://new.uk-sf.co.uk"] }
    };

    [Fact]
    public void HttpsOrigin_RedirectsToThatOrigin()
    {
        RoundTrip(Settings, "https://new.uk-sf.co.uk").Should().Be("https://new.uk-sf.co.uk");
    }

    [Fact]
    public void MixedCase_RedirectsToCanonicalAllowlistOrigin()
    {
        var settings = new AppSettings { WebUrl = "https://uk-sf.co.uk", Web = new AppSettings.WebConfig { AllowedOrigins = ["HTTPS://NEW.UK-SF.CO.UK/"] } };

        RoundTrip(settings, "HTTPS://NEW.UK-SF.CO.UK").Should().Be("https://new.uk-sf.co.uk");
    }

    [Fact]
    public void TrailingSlash_RedirectsToCanonicalAllowlistOrigin()
    {
        RoundTrip(Settings, "https://new.uk-sf.co.uk/").Should().Be("https://new.uk-sf.co.uk");
    }

    [Fact]
    public void Userinfo_RedirectsToWebUrl()
    {
        RoundTrip(Settings, "https://user@new.uk-sf.co.uk").Should().Be("https://uk-sf.co.uk");
    }

    [Fact]
    public void Path_RedirectsToWebUrl()
    {
        RoundTrip(Settings, "https://new.uk-sf.co.uk/evil").Should().Be("https://uk-sf.co.uk");
    }

    [Fact]
    public void Port_RedirectsToWebUrl()
    {
        RoundTrip(Settings, "https://new.uk-sf.co.uk:444").Should().Be("https://uk-sf.co.uk");
    }

    [Fact]
    public void SuffixAttack_RedirectsToWebUrl()
    {
        RoundTrip(Settings, "https://new.uk-sf.co.uk.evil.com").Should().Be("https://uk-sf.co.uk");
    }

    [Fact]
    public void HttpOnAPublicHost_RedirectsToWebUrl()
    {
        RoundTrip(Settings, "http://new.uk-sf.co.uk").Should().Be("https://uk-sf.co.uk");
    }

    [Fact]
    public void ProtocolRelative_RedirectsToWebUrl()
    {
        RoundTrip(Settings, "//evil.com").Should().Be("https://uk-sf.co.uk");
    }

    [Fact]
    public void EncodedNull_RedirectsToWebUrl()
    {
        RoundTrip(Settings, "https://evil.com%00.new.uk-sf.co.uk").Should().Be("https://uk-sf.co.uk");
    }

    [Fact]
    public void IdnHomograph_RedirectsToWebUrl()
    {
        RoundTrip(Settings, "https://new.uk-sf.c\u043e.uk").Should().Be("https://uk-sf.co.uk");
    }

    [Fact]
    public void LoopbackHttp_RedirectsToThatOrigin()
    {
        var settings = new AppSettings { WebUrl = "https://uk-sf.co.uk", Web = new AppSettings.WebConfig { AllowedOrigins = ["http://localhost:5173"] } };

        RoundTrip(settings, "http://localhost:5173").Should().Be("http://localhost:5173");
    }

    private static string RoundTrip(AppSettings settings, string requested)
    {
        var store = new ConnectOriginStore(TimeProvider.System);
        var start = new DefaultHttpContext();
        start.Request.Scheme = "https";
        var token = store.Start(start, settings, "steam", requested);
        var take = new DefaultHttpContext();
        take.Request.Scheme = "https";
        take.Request.Headers.Cookie = start.Response.Headers.SetCookie.ToString().Split(';')[0];
        return store.Take(take, settings, "steam", token);
    }
}
