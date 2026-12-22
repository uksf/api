using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.ArmaServer.Tests.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryKillRecoveryTests : GameServerProcessManagerTestBase, IDisposable
{
    private static readonly TrackedProcess Dedicated = new(4242, new DateTime(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc), "boot-a", 900);
    private readonly TelemetrySpool _spool;

    public TelemetryKillRecoveryTests() : this(new TelemetrySpool()) { }

    private TelemetryKillRecoveryTests(TelemetrySpool spool) : base(spool.Service) => _spool = spool;

    [Fact]
    public async Task AfterKill_RecoveryWaitsWhileExitIsUnprovenThenArchivesTheLaunchOnce()
    {
        var live = TestProcess.Sight(Dedicated);
        var launch = _spool.Launch(Dedicated);
        _spool.Write(launch, "run", 1, "1.seg.gz", TestSegments.Sealed("run", 1, 1, "kept"));
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Alpha",
            Status = new GameServerStatus()
        };
        TestProcess.Assign(server, Dedicated);
        _servers.Add(server);
        _mockProcessUtilities.Setup(x => x.FindProcessById(Dedicated.ProcessId)).Returns(Process.GetCurrentProcess());
        _mockProcessUtilities.Setup(x => x.KillProcess(It.IsAny<Process>())).Throws(new Win32Exception(5));

        await _sut.KillServerAsync(server);
        await _spool.Pass();

        server.ProcessId.Should().Be(Dedicated.ProcessId);
        (await _spool.Index.Get("run", 1, 1)).Should().BeNull();
        Directory.Exists(launch.Folder).Should().BeTrue();
        _spool.Service.Launches.Read().Items.Should().ContainSingle();

        live.Exit(Dedicated.ProcessId);
        await _spool.Pass();
        await _spool.Pass();

        (await _spool.Index.Get("run", 1, 1)).Should().NotBeNull();
        Directory.GetFiles(_spool.Archive).Should().ContainSingle();
        Directory.Exists(launch.Folder).Should().BeFalse();
        _spool.Service.Launches.Read().Items.Should().BeEmpty();
    }

    public void Dispose() => _spool.Dispose();
}
