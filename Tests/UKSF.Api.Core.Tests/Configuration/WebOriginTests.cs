using System;
using FluentAssertions;
using UKSF.Api.Core.Configuration;
using Xunit;

namespace UKSF.Api.Core.Tests.Configuration;

public class WebOriginTests
{
    [Fact]
    public void HttpsOrigin_IsCanonical()
    {
        WebOrigin.TryCanonicalise("https://new.uk-sf.co.uk", out var origin).Should().BeTrue();
        origin.Should().Be("https://new.uk-sf.co.uk");
    }

    [Fact]
    public void MixedCase_IsLowercaseWithoutSlash()
    {
        WebOrigin.TryCanonicalise("HTTPS://NEW.UK-SF.CO.UK", out var origin).Should().BeTrue();
        origin.Should().Be("https://new.uk-sf.co.uk");
    }

    [Fact]
    public void TrailingSlash_IsOmitted()
    {
        WebOrigin.TryCanonicalise("https://new.uk-sf.co.uk/", out var origin).Should().BeTrue();
        origin.Should().Be("https://new.uk-sf.co.uk");
    }

    [Fact]
    public void Userinfo_IsRejected()
    {
        WebOrigin.TryCanonicalise("https://user@new.uk-sf.co.uk", out var origin).Should().BeFalse();
        origin.Should().BeNull();
    }

    [Fact]
    public void Path_IsRejected()
    {
        WebOrigin.TryCanonicalise("https://new.uk-sf.co.uk/evil", out var origin).Should().BeFalse();
        origin.Should().BeNull();
    }

    [Fact]
    public void Query_IsRejected()
    {
        WebOrigin.TryCanonicalise("https://new.uk-sf.co.uk?next=/", out var origin).Should().BeFalse();
        origin.Should().BeNull();
    }

    [Fact]
    public void Fragment_IsRejected()
    {
        WebOrigin.TryCanonicalise("https://new.uk-sf.co.uk#evil", out var origin).Should().BeFalse();
        origin.Should().BeNull();
    }

    [Fact]
    public void NonDefaultPort_IsKept()
    {
        WebOrigin.TryCanonicalise("https://new.uk-sf.co.uk:444", out var origin).Should().BeTrue();
        origin.Should().Be("https://new.uk-sf.co.uk:444");
    }

    [Fact]
    public void HttpOnAPublicHost_IsRejected()
    {
        WebOrigin.TryCanonicalise("http://new.uk-sf.co.uk", out var origin).Should().BeFalse();
        origin.Should().BeNull();
    }

    [Fact]
    public void ProtocolRelative_IsRejected()
    {
        WebOrigin.TryCanonicalise("//evil.com", out var origin).Should().BeFalse();
        origin.Should().BeNull();
    }

    [Fact]
    public void SuffixAttack_IsADifferentOrigin()
    {
        WebOrigin.TryCanonicalise("https://new.uk-sf.co.uk.evil.com", out var origin).Should().BeTrue();
        origin.Should().Be("https://new.uk-sf.co.uk.evil.com");
    }

    [Fact]
    public void EncodedNull_IsRejected()
    {
        WebOrigin.TryCanonicalise("https://evil.com%00.new.uk-sf.co.uk", out var origin).Should().BeFalse();
        origin.Should().BeNull();
    }

    [Fact]
    public void IdnHomograph_IsNotTheAsciiHost()
    {
        WebOrigin.TryCanonicalise("https://new.uk-sf.c\u043e.uk", out var origin).Should().BeTrue();
        origin.Should().Be("https://new.uk-sf.xn--c-1tb.uk");
        origin.Should().NotBe("https://new.uk-sf.co.uk");
    }

    [Fact]
    public void UnicodeHost_IsPunycode()
    {
        WebOrigin.TryCanonicalise("https://b\u00fccher.example", out var unicode).Should().BeTrue();
        WebOrigin.TryCanonicalise("https://xn--bcher-kva.example", out var punycode).Should().BeTrue();

        unicode.Should().Be("https://xn--bcher-kva.example");
        punycode.Should().Be(unicode);
    }

    [Fact]
    public void LoopbackHttp_IsCanonical()
    {
        WebOrigin.TryCanonicalise("http://localhost:5173", out var origin).Should().BeTrue();
        origin.Should().Be("http://localhost:5173");
    }

    [Fact]
    public void InvalidEntry_RejectsTheWholeSet()
    {
        var act = () => WebOrigin.CanonicaliseAll(["https://uk-sf.co.uk", "//evil.com"]);

        act.Should().Throw<InvalidOperationException>().WithMessage("Invalid web origin '//evil.com'.");
    }
}
