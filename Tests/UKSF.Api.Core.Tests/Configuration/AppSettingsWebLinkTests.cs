using FluentAssertions;
using UKSF.Api.Core.Configuration;
using Xunit;

namespace UKSF.Api.Core.Tests.Configuration;

public class AppSettingsWebLinkTests
{
    [Theory]
    [InlineData("https://dev.uk-sf.co.uk", "/modpack/releases?version=5.23.8", "https://dev.uk-sf.co.uk/modpack/releases?version=5.23.8")]
    [InlineData("https://uk-sf.co.uk/", "login?reset=abc", "https://uk-sf.co.uk/login?reset=abc")]
    [InlineData("https://new.uk-sf.co.uk/", "/command/requests", "https://new.uk-sf.co.uk/command/requests")]
    public void JoinsWebUrlAndPathWithOneSlash(string webUrl, string path, string expected)
    {
        new AppSettings { WebUrl = webUrl }.WebLink(path).Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void FallsBackToLocalFrontendWhenWebUrlIsNotSet(string webUrl)
    {
        new AppSettings { WebUrl = webUrl }.WebLink("/login").Should().Be("http://localhost:4200/login");
    }
}
