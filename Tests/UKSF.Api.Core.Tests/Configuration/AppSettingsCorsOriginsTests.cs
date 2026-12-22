using System;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using UKSF.Api.Core.Configuration;
using Xunit;

namespace UKSF.Api.Core.Tests.Configuration;

public class AppSettingsCorsOriginsTests
{
    [Fact]
    public void Production_AllowsOnlyItsWebAndApiUrls()
    {
        var appSettings = new AppSettings
        {
            Environment = "Production",
            WebUrl = "https://uk-sf.co.uk",
            ApiUrl = "https://api.uk-sf.co.uk"
        };

        appSettings.CorsOrigins().Should().Equal("https://uk-sf.co.uk", "https://api.uk-sf.co.uk");
    }

    [Fact]
    public void Development_AllowsLocalFrontendsAndItsWebAndApiUrls()
    {
        var appSettings = new AppSettings
        {
            Environment = "Development",
            WebUrl = "https://dev.uk-sf.co.uk",
            ApiUrl = "https://api-dev.uk-sf.co.uk"
        };

        appSettings.CorsOrigins().Should().Equal("http://localhost:4200", "http://localhost:4300", "https://dev.uk-sf.co.uk", "https://api-dev.uk-sf.co.uk");
    }

    [Fact]
    public void TestHostnames_FollowTheConfiguredUrls()
    {
        var appSettings = new AppSettings
        {
            Environment = "Production",
            WebUrl = "https://new.uk-sf.co.uk/",
            ApiUrl = "https://api-new.uk-sf.co.uk/"
        };

        appSettings.CorsOrigins().Should().Equal("https://new.uk-sf.co.uk", "https://api-new.uk-sf.co.uk");
    }

    [Fact]
    public void LocalDevelopment_WithEmptyUrls_AllowsOnlyLocalFrontends()
    {
        var appSettings = new AppSettings
        {
            Environment = "Development",
            WebUrl = "",
            ApiUrl = ""
        };

        appSettings.CorsOrigins().Should().Equal("http://localhost:4200", "http://localhost:4300");
    }

    [Fact]
    public void Production_AllowsConfiguredAdditionalWebOrigin()
    {
        var appSettings = new AppSettings
        {
            Environment = "Production",
            WebUrl = "https://uk-sf.co.uk",
            ApiUrl = "https://api.uk-sf.co.uk"
        };
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(
                                                                                             new System.Collections.Generic.Dictionary<string, string>
                                                                                                 {
                                                                                                     ["Web:AllowedOrigins:0"] = "https://new.uk-sf.co.uk"
                                                                                                 }
                                                                                         )
                                                                                         .Build();
        Microsoft.Extensions.Configuration.ConfigurationBinder.Bind(configuration, appSettings);

        appSettings.CorsOrigins().Should().Equal("https://uk-sf.co.uk", "https://api.uk-sf.co.uk", "https://new.uk-sf.co.uk");
    }

    [Fact]
    public void Production_RejectsAnInvalidAdditionalOrigin()
    {
        var appSettings = new AppSettings
        {
            Environment = "Production",
            WebUrl = "https://uk-sf.co.uk",
            ApiUrl = "https://api.uk-sf.co.uk",
            Web = new AppSettings.WebConfig { AllowedOrigins = ["//evil.com"] }
        };

        var act = () => appSettings.CorsOrigins();

        act.Should().Throw<InvalidOperationException>().WithMessage("Invalid web origin '//evil.com'.");
    }

    [Fact]
    public void UnknownEnvironment_AllowsNothing()
    {
        var appSettings = new AppSettings
        {
            Environment = "Staging",
            WebUrl = "https://uk-sf.co.uk",
            ApiUrl = "https://api.uk-sf.co.uk"
        };

        appSettings.CorsOrigins().Should().BeEmpty();
    }
}
