using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryEntryPointLaunchTests : IDisposable
{
    private static readonly TrackedProcess Server = new(8100, DateTime.UnixEpoch, "boot-a", 81);
    private readonly Mock<IProcessUtilities> _processes = new();
    private readonly TelemetrySpool _spool = new();

    private void Spawns(string arguments, TrackedProcess tracked) =>
        _processes.Setup(x => x.LaunchManagedProcess(
                             It.IsAny<string>(),
                             It.Is<string>(a => a.StartsWith(arguments)),
                             ProcessPriorityClass.Normal,
                             It.IsAny<IReadOnlyDictionary<string, string>>()
                         )
                  )
                  .Returns(tracked.ProcessId);

    [Fact]
    public void GameDataExportLaunch_RecordsTheExportServer()
    {
        TestProcess.Sight(Server);
        Spawns("", Server);
        var root = Path.Combine(_spool.Home, "release");
        Directory.CreateDirectory(Path.Combine(root, "Repo"));
        var variables = new Mock<IVariablesService>();
        foreach (var (key, value) in new[] { ("SERVER_PATH_RELEASE", root), ("MODPACK_PATH_RELEASE", root), ("SERVER_COMMAND_PASSWORD", "pw") })
        {
            variables.Setup(x => x.GetVariable(key)).Returns(new DomainVariableItem { Key = key, Item = value });
        }

        var synthetic = new SyntheticServerLauncher(_processes.Object, root, root, root, begin: _spool.Service.Begin);
        var result = new GameDataExportProcessLauncher(synthetic, variables.Object).Launch("8c1f9d22-0000", "5.23.8");

        var record = _spool.Service.Launches.Read().Items.Should().ContainSingle().Subject;
        record.ServerId.Should().Be("GameDataExport");
        record.Slot.Should().Be("dedi");
        record.Identity.Should().Be(Server);
        result.Tracked.Should().Be(Server);
    }

    public void Dispose() => _spool.Dispose();
}
