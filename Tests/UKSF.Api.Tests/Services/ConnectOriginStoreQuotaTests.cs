using System;
using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class ConnectOriginStoreQuotaTests
{
    private static readonly AppSettings Settings = new()
    {
        WebUrl = "https://uk-sf.co.uk", Web = new AppSettings.WebConfig { AllowedOrigins = ["https://new.uk-sf.co.uk"] }
    };

    [Fact]
    public void ExpiredEntryDoesNotCountAgainstCapacity()
    {
        var clock = new SettableClock(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        var store = new ConnectOriginStore(clock, 1);
        store.Start(Context("203.0.113.1"), Settings, "steam", "https://new.uk-sf.co.uk");
        clock.UtcNow = clock.UtcNow.AddMinutes(10);
        var context = Context("203.0.113.2");

        var token = store.Start(context, Settings, "steam", "https://new.uk-sf.co.uk");

        Take(store, context, token).Should().Be("https://new.uk-sf.co.uk");
    }

    [Fact]
    public void UnexpiredCapacityThrows429()
    {
        var store = new ConnectOriginStore(TimeProvider.System, 1);
        store.Start(Context("203.0.113.1"), Settings, "steam", "https://new.uk-sf.co.uk");

        var act = () => store.Start(Context("203.0.113.2"), Settings, "steam", "https://new.uk-sf.co.uk");

        act.Should().Throw<UksfException>().Which.StatusCode.Should().Be(429);
    }

    [Fact]
    public void AddressCapDoesNotBlockAnotherAddress()
    {
        var store = new ConnectOriginStore(TimeProvider.System);
        for (var i = 0; i < ConnectOriginStore.MaxStartsPerAddress; i++)
        {
            store.Start(Context("203.0.113.1"), Settings, "steam", "https://new.uk-sf.co.uk");
        }

        var blocked = () => store.Start(Context("203.0.113.1"), Settings, "steam", "https://new.uk-sf.co.uk");
        blocked.Should().Throw<UksfException>().Which.StatusCode.Should().Be(429);
        var other = Context("203.0.113.2");

        var token = store.Start(other, Settings, "steam", "https://new.uk-sf.co.uk");

        Take(store, other, token).Should().Be("https://new.uk-sf.co.uk");
    }

    [Fact]
    public void UnknownOriginDoesNotConsumeASlot()
    {
        var store = new ConnectOriginStore(TimeProvider.System, 1);
        store.Start(Context("203.0.113.9"), Settings, "steam", "https://evil.com");
        store.Start(Context("203.0.113.9"), Settings, "steam", "");
        store.Start(Context("203.0.113.9"), Settings, "steam", "//evil.com");
        var context = Context("203.0.113.9");

        var token = store.Start(context, Settings, "steam", "https://new.uk-sf.co.uk");

        Take(store, context, token).Should().Be("https://new.uk-sf.co.uk");
    }

    [Fact]
    public void DeleteCookieUsesSecureSameSiteAndPath()
    {
        var store = new ConnectOriginStore(TimeProvider.System);
        var start = Context("203.0.113.1");
        var token = store.Start(start, Settings, "steam", "https://new.uk-sf.co.uk");
        var take = Context("203.0.113.1");
        take.Request.Headers.Cookie = start.Response.Headers.SetCookie.ToString().Split(';')[0];

        store.Take(take, Settings, "steam", token);

        take.Response.Headers.SetCookie.ToString().Should().Be($"connect-{token}=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/; secure; samesite=lax");
    }

    private static string Take(ConnectOriginStore store, DefaultHttpContext context, string token)
    {
        context.Request.Headers.Cookie = context.Response.Headers.SetCookie.ToString().Split(';')[0];
        return store.Take(context, Settings, "steam", token);
    }

    private static DefaultHttpContext Context(string address)
    {
        return new DefaultHttpContext { Connection = { RemoteIpAddress = IPAddress.Parse(address) }, Request = { Scheme = "https" } };
    }

    private sealed class SettableClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = start;

        public override DateTimeOffset GetUtcNow()
        {
            return UtcNow;
        }
    }
}
