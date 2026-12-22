using System;
using FluentAssertions;
using Fido2NetLib;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class PasskeyOriginConfigurationTests
{
    [Fact]
    public void UnsetAllowedOrigins_UsesOnlyTheWebUrlAuthority()
    {
        var configuration = PasskeyService.Configuration(new AppSettings { WebUrl = "https://uk-sf.co.uk" });

        configuration.FullyQualifiedOrigins.Should().Equal("https://uk-sf.co.uk");
    }

    [Fact]
    public void UnsetSettings_DoNotFailStartup()
    {
        var act = () => PasskeyService.ValidateConfiguration(new AppSettings { WebUrl = "", ApiUrl = "" });

        act.Should().NotThrow();
    }

    [Fact]
    public void EvilOriginWithForeignRpId_ThrowsAtStartup()
    {
        var act = () => PasskeyService.ValidateConfiguration(
            new AppSettings
            {
                WebUrl = "https://uk-sf.co.uk",
                ApiUrl = "https://api.uk-sf.co.uk",
                Passkeys = new AppSettings.PasskeysConfig { RpId = "uk-sf.co.uk" },
                Web = new AppSettings.WebConfig { AllowedOrigins = ["https://evil.com"] }
            }
        );

        act.Should().Throw<Fido2ConfigurationException>();
    }

    [Fact]
    public void SubdomainOriginWithParentRpId_IsAccepted()
    {
        var configuration = PasskeyService.Configuration(
            new AppSettings
            {
                WebUrl = "https://uk-sf.co.uk",
                Passkeys = new AppSettings.PasskeysConfig { RpId = "uk-sf.co.uk" },
                Web = new AppSettings.WebConfig { AllowedOrigins = ["https://new.uk-sf.co.uk"] }
            }
        );

        configuration.FullyQualifiedOrigins.Should().BeEquivalentTo("https://uk-sf.co.uk", "https://new.uk-sf.co.uk");
    }

    [Fact]
    public void ProtocolRelativeOrigin_ThrowsAtStartup()
    {
        var act = () => PasskeyService.ValidateConfiguration(
            new AppSettings
            {
                WebUrl = "https://uk-sf.co.uk",
                ApiUrl = "https://api.uk-sf.co.uk",
                Web = new AppSettings.WebConfig { AllowedOrigins = ["//evil.com"] }
            }
        );

        act.Should().Throw<InvalidOperationException>().WithMessage("Invalid web origin '//evil.com'.");
    }

    [Fact]
    public void LoopbackAllowedOrigin_IsNotAPasskeyOrigin()
    {
        var configuration = PasskeyService.Configuration(
            new AppSettings
            {
                WebUrl = "https://dev.uk-sf.co.uk",
                Passkeys = new AppSettings.PasskeysConfig { RpId = "uk-sf.co.uk" },
                Web = new AppSettings.WebConfig { AllowedOrigins = ["https://new-dev.uk-sf.co.uk", "http://localhost:5173"] }
            }
        );

        configuration.FullyQualifiedOrigins.Should().BeEquivalentTo("https://dev.uk-sf.co.uk", "https://new-dev.uk-sf.co.uk");
    }
}
