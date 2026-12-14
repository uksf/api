using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

[Collection("telemetry-spool")]
public sealed class TelemetryConfigurationTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "telemetry-config-tests", Guid.NewGuid().ToString("N"));
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly Mock<IProcessUtilities> _processes = new();
    private string _arguments;

    public TelemetryConfigurationTests()
    {
        _processes.Setup(x => x.LaunchManagedProcess(
                             It.IsAny<string>(),
                             It.IsAny<string>(),
                             It.IsAny<ProcessPriorityClass>(),
                             It.IsAny<IReadOnlyDictionary<string, string>>()
                         )
                  )
                  .Callback<string, string, ProcessPriorityClass, IReadOnlyDictionary<string, string>>((_, arguments, _, _) => _arguments = arguments)
                  .Returns(7777);
    }

    private string Archive => Path.Combine(_home, "archive");
    private string State => Path.Combine(_home, "state");
    private string Spool => Path.Combine(_home, "spool");

    public static TheoryData<string, string, string> Invalid =>
        new()
        {
            { "archive path", "bad\0archive", null },
            { "state path", null, "bad\0state" },
            { "archive inside state", "state/archive", "state" },
            { "state inside archive", "archive", "archive/state" },
            { "archive inside spool", "spool/archive", null },
            { "state inside spool", null, "spool/state" }
        };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task InvalidConfiguration_DisablesTelemetryWithoutStoppingStartupOrLaunch(string _, string archive, string state)
    {
        TestProcess.Sight(new TrackedProcess(7777, DateTime.UnixEpoch, "boot", 1));
        var service = new TelemetryService(new TelemetryMemoryIndex(), Config(archive, state), logger: _logger.Object);
        var startup = new TelemetryStartup(service);

        await startup.StartAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        var stored = await service.Store("run", 1, 1, TestSegments.Hash(Segment), new MemoryStream(Segment), CancellationToken.None);
        var launch = service.Begin("srv", Path.Combine(_home, "arma3server_x64"));
        launch.Start(_processes.Object, "arma3server_x64", "-port=2302", ProcessPriorityClass.Normal, "dedi");
        await startup.StopAsync(CancellationToken.None);

        stored.Status.Should().Be("retry");
        stored.Receipt.Should().BeNull();
        _arguments.Should().Be("-port=2302");
        FilesUnder(_home).Should().BeEmpty();
        _logger.Verify(x => x.LogError(It.Is<string>(message => message.StartsWith("Telemetry is disabled")), It.IsAny<Exception>()), Times.Once);
    }

    [Fact]
    public async Task MalformedRecordBesideAValidOne_IsSkippedWithAWarningAndTheValidOneIsArchived()
    {
        using var spool = new TelemetrySpool();
        TestProcess.Sight();
        var valid = spool.Launch(new TrackedProcess(4242, DateTime.UnixEpoch, "boot-a", 1));
        spool.Write(valid, "run", 1, "1.seg.gz", TestSegments.Sealed("run", 1, 1, "kept"));
        var malformed = new TelemetryLaunchRecord
        {
            Id = "0malformed",
            ServerId = "srv",
            LaunchId = "launch",
            Slot = "dedi",
            ProcessId = 4243,
            StartedAt = DateTime.UnixEpoch,
            SpoolRoot = Path.GetFullPath(spool.Spool) + "\0bad"
        };
        File.WriteAllText(Path.Combine(spool.State, "0malformed.json"), System.Text.Json.JsonSerializer.Serialize(malformed));

        await spool.Pass();

        (await spool.Index.Get("run", 1, 1)).Should().NotBeNull();
        spool.Warnings.Should().Contain(x => x.Contains("0malformed.json") && x.Contains("launch state is incomplete"));
    }

    private static readonly byte[] Segment = TestSegments.Sealed("run", 1, 1, "row");

    private IConfiguration Config(string archive, string state) =>
        new ConfigurationBuilder().AddInMemoryCollection(
                                      new Dictionary<string, string>
                                      {
                                          ["Telemetry:StorageRoot"] = Under(archive ?? "archive"),
                                          ["Telemetry:StateRoot"] = Under(state ?? "state"),
                                          ["Telemetry:SpoolRoot"] = Spool
                                      }
                                  )
                                  .Build();

    private string Under(string relative) => relative.Contains('\0') ? relative : Path.Combine(_home, relative);

    private static IEnumerable<string> FilesUnder(string root) => Directory.Exists(root) ? Directory.GetFiles(root, "*", SearchOption.AllDirectories) : [];

    public void Dispose()
    {
        if (Directory.Exists(_home)) Directory.Delete(_home, true);
    }
}
