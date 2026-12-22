using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryEntryPointLaunchTests : IDisposable
{
    private static readonly TrackedProcess Server = new(8100, DateTime.UnixEpoch, "boot-a", 81);
    private static readonly TrackedProcess FirstClient = new(8101, DateTime.UnixEpoch, "boot-a", 82);
    private static readonly TrackedProcess SecondClient = new(8102, DateTime.UnixEpoch, "boot-a", 83);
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
    public async Task DeferredDevRunHeadlessClients_EachRecordTheirOwnLaunchWhenTheMissionStarts()
    {
        TestProcess.Sight(Server, FirstClient, SecondClient);
        Spawns("-server", Server);
        Spawns("hc1", FirstClient);
        Spawns("hc2", SecondClient);
        var launch = _spool.Service.Begin("DevRun_1", Path.Combine(_spool.Home, "arma3server_x64"));
        var started = launch.Start(_processes.Object, "exe", "-server", ProcessPriorityClass.Normal, "dedi");
        var launcher = new Mock<IDevRunLauncher>();
        launcher.Setup(x => x.CleanUpPreviousRuns()).Returns([]);
        launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), 2))
                .Returns(
                    new SyntheticLaunchResult(started, "p", "m", launch, [new ProcessLaunch("exe", "hc1", "hc-0"), new ProcessLaunch("exe", "hc2", "hc-1")])
                );
        var gate = new Mock<IArmaSyntheticLaunchGate>();
        gate.Setup(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<Action>()))
            .Returns((string _, Action launch) =>
                {
                    launch();
                    return SyntheticAdmission.Acquired;
                }
            );
        var context = new Mock<IDevRunsContext>();
        context.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, object>>>(), It.IsAny<object>())).Returns(Task.CompletedTask);
        context.Setup(x => x.GetSingle(It.IsAny<Func<DomainDevRun, bool>>())).Returns(new DomainDevRun { Id = "id", Status = DevRunStatus.Running });
        var service = new DevRunService(
            launcher.Object,
            context.Object,
            _processes.Object,
            gate.Object,
            new Mock<IVariablesService>().Object,
            new Mock<IUksfLogger>().Object,
            20,
            30
        );
        var runId = service.Trigger("diag_log 1;", [], null, null, 2).RunId;
        _spool.Service.Launches.Read().Items.Select(x => x.Slot).Should().Equal("dedi");

        await service.AppendLogAsync(runId, DevRunLauncher.MissionRunningLogLine);

        var records = _spool.Service.Launches.Read().Items;
        records.Select(x => (x.Slot, x.Identity)).Should().BeEquivalentTo([("dedi", Server), ("hc-0", FirstClient), ("hc-1", SecondClient)]);
        records.Select(x => x.LaunchId).Distinct().Should().ContainSingle();
    }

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
