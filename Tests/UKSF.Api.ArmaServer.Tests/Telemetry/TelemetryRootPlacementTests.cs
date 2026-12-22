using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryRootPlacementTests : IDisposable
{
    private readonly TempDirectory _temp = new("telemetry-placement");
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly string _insideTheApplication = Path.Combine(AppContext.BaseDirectory, "telemetry-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => _temp.Dispose();

    private async Task<TelemetryService> Started(string storageRoot, string stateRoot)
    {
        var settings = new Dictionary<string, string> { ["Telemetry:SpoolRoot"] = _temp.Combine("spool") };
        if (storageRoot is not null) settings["Telemetry:StorageRoot"] = storageRoot;
        if (stateRoot is not null) settings["Telemetry:StateRoot"] = stateRoot;
        var service = new TelemetryService(
            new TelemetryMemoryIndex(),
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            logger: _logger.Object
        );
        var startup = new TelemetryStartup(service);
        await startup.StartAsync(CancellationToken.None);
        await startup.StopAsync(CancellationToken.None);
        return service;
    }

    [Fact]
    public async Task BothRootsUnset_StartsWithTelemetryOff()
    {
        var service = await Started(null, null);

        service.Enabled.Should().BeFalse();
        service.Begin("srv", _temp.Combine("arma3server_x64")).SpoolRoot.Should().BeNull();
        _logger.Verify(x => x.LogWarning("Telemetry is off because Telemetry:StorageRoot and Telemetry:StateRoot are not both set"), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARootInsideTheApplicationFolder_RefusesStartup(bool storage)
    {
        var start = () => storage ? Started(_insideTheApplication, _temp.Combine("state")) : Started(_temp.Combine("archive"), _insideTheApplication);

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("*inside the application folder*");

        Directory.Exists(_insideTheApplication).Should().BeFalse();
        var key = storage ? "Telemetry:StorageRoot" : "Telemetry:StateRoot";
        _logger.Verify(x => x.LogError(It.Is<string>(message => message.StartsWith(key + " " + _insideTheApplication))), Times.Once);
    }

    [Fact]
    public async Task BothRootsOutsideTheApplicationFolder_StartsWithTelemetryOn()
    {
        var service = await Started(_temp.Combine("archive"), _temp.Combine("state"));

        service.Enabled.Should().BeTrue();
        service.Begin("srv", _temp.Combine("arma3server_x64")).SpoolRoot.Should().Be(_temp.Combine("spool"));
    }
}
