using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryRootRuleTests : GameServerProcessManagerTestBase
{
    private TelemetryFixParts Parts() =>
        new()
        {
            Context = _mockContext,
            Servers = _servers,
            Helpers = _mockHelpers,
            Process = _mockProcessUtilities,
            Http = _mockHttpClientFactory,
            Hub = _mockServersHub,
            Missions = _mockMissionsService,
            Rpt = _mockRptLogService,
            Stats = _mockMissionStatsService,
            Capture = _mockOpSessionCaptureService,
            Variables = _mockVariablesService,
            Logger = _mockLogger
        };

    [Fact]
    public async Task ConfigOnly_LaunchPassesThatRoot_AndGoneArchivesThoseBytes()
    {
        using var support = new TelemetryFixSupport(Parts(), Path.Combine(Path.GetTempPath(), "cfg-only-" + Path.GetRandomFileName()), null);
        await Prove(support, Path.Combine(support.Home, "exe"), "config-row");
    }

    [Fact]
    public async Task EnvOnly_LaunchPassesThatRoot_AndGoneArchivesThoseBytes()
    {
        var env = Path.Combine(Path.GetTempPath(), "env-only-" + Path.GetRandomFileName());
        using var support = new TelemetryFixSupport(Parts(), null, env);
        await Prove(support, Path.Combine(support.Home, "exe"), "env-row");
    }

    [Fact]
    public async Task ConfigBeatsEnv_LaunchPassesTheConfigRoot_AndGoneArchivesThoseBytes()
    {
        var config = Path.Combine(Path.GetTempPath(), "both-cfg-" + Path.GetRandomFileName());
        var env = Path.Combine(Path.GetTempPath(), "both-env-" + Path.GetRandomFileName());
        using var support = new TelemetryFixSupport(Parts(), config, env);
        var passed = await Prove(support, Path.Combine(support.Home, "exe"), "both-row");
        passed.Should().Be(Path.GetFullPath(config));
        passed.Should().NotBe(Path.GetFullPath(env));
    }

    [Fact]
    public async Task NeitherSet_TwoInstallations_GoneArchivesEachExecutableDefault()
    {
        using var support = new TelemetryFixSupport(Parts(), null, null);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        var firstExe = Path.Combine(support.Home, "a", "arma3server_x64.exe");
        var secondExe = Path.Combine(support.Home, "b", "arma3server_x64.exe");
        var first = TelemetryFixSupport.Body("first-row").Replace("run-1", "run-a");
        var second = TelemetryFixSupport.Body("second-row").Replace("run-1", "run-b");
        var firstRoot = await support.Launch("s1", firstExe, first, true);
        string secondRoot = null;
        _mockProcessUtilities.Setup(x => x.LaunchManagedProcess(
                                        secondExe,
                                        It.IsAny<string>(),
                                        ProcessPriorityClass.AboveNormal,
                                        It.IsAny<IReadOnlyDictionary<string, string>>()
                                    )
                             )
                             .Callback<string, string, ProcessPriorityClass, IReadOnlyDictionary<string, string>>((_, args, _, env) =>
                                 {
                                     secondRoot = env["UKSF_TELEMETRY_DIR"];
                                     TelemetryFixSupport.WriteSegment(secondRoot, args, second);
                                 }
                             )
                             .Returns(4243);
        var secondServer = new DomainGameServer
        {
            Id = "s2",
            Name = "s2",
            NumberHeadlessClients = 0,
            HeadlessClients = [],
            Status = new GameServerStatus()
        };
        _servers.Add(secondServer);
        _mockHelpers.Setup(x => x.GetGameServerExecutablePath(secondServer)).Returns(secondExe);
        _mockHelpers.Setup(x => x.FormatGameServerLaunchArguments(secondServer)).Returns("-port=2303");
        _mockHelpers.Setup(x => x.GetGameServerConfigPath(secondServer)).Returns(Path.Combine(support.Home, "s2.cfg"));
        _mockHelpers.Setup(x => x.FormatGameServerConfig(secondServer, 10, "mission.Altis.pbo")).Returns("config");
        await support.Manager.LaunchServerAsync(secondServer, "mission.Altis.pbo", "user", 10);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(1500);

        firstRoot.Should().Be(Path.Combine(Path.GetFullPath(Path.GetDirectoryName(firstExe)!), "uksf_telemetry"));
        secondRoot.Should().Be(Path.Combine(Path.GetFullPath(Path.GetDirectoryName(secondExe)!), "uksf_telemetry"));
        support.RecordContains(firstRoot).Should().BeTrue();
        support.RecordContains(secondRoot).Should().BeTrue();
        support.ReadArchive(first).Should().Be(first);
        support.ReadArchive(second).Should().Be(second);
    }

    private async Task<string> Prove(TelemetryFixSupport support, string executable, string row)
    {
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        var body = TelemetryFixSupport.Body(row);
        var passed = await support.Launch("s1", executable, body, true);
        support.RecordContains(passed).Should().BeTrue();
        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(1500);
        support.ReadArchive(body).Should().Be(body);
        return passed;
    }
}
