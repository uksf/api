using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core.Processes;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryVerifyLaunchTests : IDisposable
{
    private static readonly TrackedProcess Spawned = new(7777, new DateTime(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc), "boot-a", 77);
    private readonly FakeSystemctl _systemctl = new();
    private readonly TelemetrySpool _spool = new();
    private readonly Mock<IProcessUtilities> _processes = new();
    private string _arguments;
    private IReadOnlyDictionary<string, string> _environment;

    public TelemetryVerifyLaunchTests()
    {
        TestProcess.Sight(Spawned);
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

    public void Dispose()
    {
        _systemctl.Dispose();
        _spool.Dispose();
    }

    private string Executable => Path.Combine(_spool.Home, "arma3server_x64");

    [Theory]
    [InlineData(null)]
    [InlineData("uksf-arma@synthetic-main.service")]
    public void VerifyMode_LaunchesAPlainChildAndRecordsProcessIdentity(string unit)
    {
        _processes.Setup(x => x.Units).Returns((LaunchUnits)null);
        var launch = _spool.Service.Begin("srv", Executable);

        var started = launch.Start(_processes.Object, Executable, "-port=2302", ProcessPriorityClass.Normal, "dedi", unit);

        _systemctl.Started.Should().BeEmpty();
        Directory.EnumerateFiles(_systemctl.SpecDirectory).Should().BeEmpty();
        started.Tracked.Should().Be(Spawned);
        var record = _spool.Service.Launches.Read().Items.Should().ContainSingle().Subject;
        record.Unit.Should().BeNull();
        record.State.Should().Be(TelemetryLaunchState.Started);
        record.ProcessId.Should().Be(Spawned.ProcessId);
        record.StartedAt.Should().Be(Spawned.StartedAt);
        record.BootId.Should().Be(Spawned.BootId);
        record.StartTicks.Should().Be(Spawned.StartTicks);
        _arguments.Should().Be($"-port=2302 -uksfTelemetryServer=srv -uksfTelemetrySlot=dedi -uksfTelemetryLaunch={record.LaunchId}");
        _environment["UKSF_TELEMETRY_DIR"].Should().Be(record.SpoolRoot);
    }

    [Fact]
    public void ProductionMode_LaunchesAUnitWithTheSameArguments()
    {
        _processes.Setup(x => x.Units).Returns(_systemctl.Units);
        string spec = null;
        _systemctl.OnStart = startedUnit => spec = File.ReadAllText(Path.Combine(_systemctl.SpecDirectory, LaunchUnits.InstanceOf(startedUnit)));
        var launch = _spool.Service.Begin("srv", Executable);

        launch.Start(_processes.Object, Executable, "-port=2302", ProcessPriorityClass.Normal, "dedi");

        var unit = _systemctl.Started.Should().ContainSingle().Subject;
        unit.Should().StartWith("uksf-arma@");
        _processes.Verify(
            x => x.LaunchManagedProcess(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<ProcessPriorityClass>(),
                It.IsAny<IReadOnlyDictionary<string, string>>()
            ),
            Times.Never
        );
        var record = _spool.Service.Launches.Read().Items.Should().ContainSingle().Subject;
        record.Unit.Should().Be(unit);
        spec.Should().NotBeNull();
        var fields = spec.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        LinuxProcesses.JoinArguments(fields)
                      .Should()
                      .Contain($"-port=2302 -uksfTelemetryServer=srv -uksfTelemetrySlot=dedi -uksfTelemetryLaunch={record.LaunchId}");
        spec.Should().Contain("UKSF_TELEMETRY_DIR=" + record.SpoolRoot);
    }
}
