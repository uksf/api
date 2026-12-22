using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryLaunchTests : IDisposable
{
    private static readonly TrackedProcess Spawned = new(7777, new DateTime(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc), "boot-a", 77);
    private readonly Mock<IProcessUtilities> _processes = new();
    private readonly TelemetrySpool _spool = new();
    private string _arguments;
    private IReadOnlyDictionary<string, string> _environment;

    public TelemetryLaunchTests()
    {
        _processes.Setup(x => x.LaunchManagedProcess(
                             It.IsAny<string>(),
                             It.IsAny<string>(),
                             It.IsAny<ProcessPriorityClass>(),
                             It.IsAny<IReadOnlyDictionary<string, string>>()
                         )
                  )
                  .Callback<string, string, ProcessPriorityClass, IReadOnlyDictionary<string, string>>((_, arguments, _, environment) =>
                      {
                          _arguments = arguments;
                          _environment = environment;
                      }
                  )
                  .Returns(Spawned.ProcessId);
    }

    [Fact]
    public void Start_RecordsTheExactLaunchAndPassesTheRecordedSpool()
    {
        TestProcess.Sight(Spawned);
        var launch = _spool.Service.Begin("srv", Path.Combine(_spool.Home, "arma3server_x64"));

        var started = launch.Start(_processes.Object, "arma3server_x64", "-port=2302", ProcessPriorityClass.Normal, "hc-0");

        started.Tracked.Should().Be(Spawned);
        var record = _spool.Service.Launches.Read().Items.Should().ContainSingle().Subject;
        record.Identity.Should().Be(Spawned);
        record.Slot.Should().Be("hc-0");
        record.SpoolRoot.Should().Be(Path.GetFullPath(_spool.Spool));
        _environment["UKSF_TELEMETRY_DIR"].Should().Be(record.SpoolRoot);
        _arguments.Should().Be($"-port=2302 -uksfTelemetryServer=srv -uksfTelemetrySlot=hc-0 -uksfTelemetryLaunch={record.LaunchId}");
    }

    [Fact]
    public void SyntheticLaunch_RecordsTheDedicatedServer()
    {
        TestProcess.Sight(Spawned);
        var root = Path.Combine(_spool.Home, "synthetic");
        var mod = Path.Combine(root, "@mod");
        Directory.CreateDirectory(mod);
        var launcher = new SyntheticServerLauncher(_processes.Object, root, root, root, begin: _spool.Service.Begin);

        var result = launcher.Launch(
            new SyntheticLaunchSpec(
                ProfileName: "DevRun_1",
                ConfigFileName: "DevRun_1.cfg",
                MissionName: "DevRun_1.VR",
                ServerExecutablePath: Path.Combine(root, "arma3server_x64"),
                GamePort: 3304,
                ApiPort: 3305,
                Mods: [mod],
                ServerConfig: "",
                MissionSqm: "",
                DescriptionExt: "",
                FunctionFiles: new Dictionary<string, string>(),
                HeadlessClients: 1
            )
        );

        var record = _spool.Service.Launches.Read().Items.Should().ContainSingle().Subject;
        record.ServerId.Should().Be("DevRun_1");
        record.Slot.Should().Be("dedi");
        record.Identity.Should().Be(result.Server.Tracked);
        result.Telemetry.SpoolRoot.Should().Be(record.SpoolRoot);
        result.PendingHeadlessClients.Should().ContainSingle().Which.Slot.Should().Be("hc-0");
    }

    [Fact]
    public void SpoolFirstSeenAfterStartupInsideTheArchive_LaunchesWithoutTelemetryAndLogs()
    {
        using var broken = new TelemetrySpool("");
        TestProcess.Sight(Spawned);

        var launch = broken.Service.Begin("srv", Path.Combine(broken.Archive, "arma3server_x64"));
        var started = launch.Start(_processes.Object, "arma3server_x64", "-port=2302", ProcessPriorityClass.Normal, "dedi");

        started.ProcessId.Should().Be(Spawned.ProcessId);
        launch.SpoolRoot.Should().BeNull();
        _arguments.Should().Be("-port=2302");
        _environment.Should().BeNull();
        broken.Service.Launches.Read().Items.Should().BeEmpty();
        broken.Logger.Verify(x => x.LogError(It.Is<string>(message => message.Contains("without telemetry")), It.IsAny<Exception>()), Times.Once);
        broken.Service.Enabled.Should().BeTrue();
    }

    public void Dispose() => _spool.Dispose();
}
