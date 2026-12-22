using System;
using System.Collections.Generic;
using System.IO;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

[Collection("telemetry-spool")]
public sealed class TelemetryRootSelectionTests : IDisposable
{
    private readonly TempDirectory _temp = new("telemetry-root");
    private readonly string _previous = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");

    private string Configured => Path.Combine(_temp.Path, "configured");
    private string FromEnvironment => Path.Combine(_temp.Path, "environment");
    private string Installation => Path.Combine(_temp.Path, "arma", "release");

    private string SpoolOf(string configured, string environment)
    {
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", environment);
        var settings = new Dictionary<string, string>
        {
            ["Telemetry:StorageRoot"] = Path.Combine(_temp.Path, "archive"), ["Telemetry:StateRoot"] = Path.Combine(_temp.Path, "state")
        };
        if (configured is not null) settings["Telemetry:SpoolRoot"] = configured;
        var service = new TelemetryService(new TelemetryMemoryIndex(), new ConfigurationBuilder().AddInMemoryCollection(settings).Build()).Started();
        return service.Begin("srv", Path.Combine(Installation, "arma3server_x64")).SpoolRoot;
    }

    [Fact]
    public void ConfiguredRootOnly_IsUsed() => SpoolOf(Configured, null).Should().Be(Configured);

    [Fact]
    public void EnvironmentRootOnly_IsUsed() => SpoolOf(null, FromEnvironment).Should().Be(FromEnvironment);

    [Fact]
    public void ConfiguredRoot_WinsOverTheEnvironment() => SpoolOf(Configured, FromEnvironment).Should().Be(Configured);

    [Fact]
    public void WithNeitherRoot_EachInstallationDefaultsBesideItsExecutable() => SpoolOf(null, null).Should().Be(Path.Combine(Installation, "uksf_telemetry"));

    [Fact]
    public void InstallationFirstSeenAtLaunchWhoseSpoolEnclosesTheArchive_IsRefusedForThatLaunchAndLogged()
    {
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", null);
        var enclosing = Path.Combine(_temp.Path, "late");
        var logger = new Mock<IUksfLogger>();
        var settings = new Dictionary<string, string>
        {
            ["Telemetry:StorageRoot"] = Path.Combine(enclosing, "uksf_telemetry", "archive"), ["Telemetry:StateRoot"] = Path.Combine(_temp.Path, "state")
        };
        var service = new TelemetryService(
            new TelemetryMemoryIndex(),
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            logger: logger.Object
        ).Started();

        var refused = service.Begin("srv", Path.Combine(enclosing, "arma3server_x64"));
        var healthy = service.Begin("srv", Path.Combine(Installation, "arma3server_x64"));

        refused.SpoolRoot.Should().BeNull();
        healthy.SpoolRoot.Should().Be(Path.Combine(Installation, "uksf_telemetry"));
        service.Enabled.Should().BeTrue();
        logger.Verify(x => x.LogError("Launching srv without telemetry", It.IsAny<Exception>()), Times.Once);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", _previous);
        _temp.Dispose();
    }
}
