using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryRootChoiceTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task ConfigOnly_DeferredHcLaunchUsesTheConfiguredRoot() =>
        await ProveDeferred("cfg-only-", null, Path.Combine(Path.GetTempPath(), "unused-env-" + Path.GetRandomFileName()));

    [Fact]
    public async Task ConfigBeatsEnv_DeferredHcLaunchUsesTheConfiguredRoot()
    {
        var env = Path.Combine(Path.GetTempPath(), "hc-env-" + Path.GetRandomFileName());
        Directory.CreateDirectory(env);
        await ProveDeferred("cfg-env-", env, env);
    }

    [Fact]
    public async Task ShadowedEnvOverlap_StartupAndCopyUseTheConfiguredRoot()
    {
        var home = Path.Combine(Path.GetTempPath(), "shadow-" + Guid.NewGuid().ToString("N"));
        var config = Path.Combine(home, "spool");
        var previous = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
        try
        {
            using var support = new TelemetryFixSupport(Parts(), config, Path.Combine(home, "store"), home: home);
            await new TelemetryStartup(support.Service).StartAsync(CancellationToken.None);
            OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
            var body = TelemetryFixSupport.Body("shadow");
            var passed = await support.Launch("s1", Path.Combine(support.Home, "arma3server_x64.exe"), body, true);

            await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
            await Task.Delay(1500);

            passed.Should().Be(Path.GetFullPath(config));
            support.ReadArchive(body).Should().Be(body);
            support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeTrue();
        }
        finally
        {
            Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", previous);
            if (Directory.Exists(home)) Directory.Delete(home, true);
        }
    }

    [Fact]
    public async Task TrustedRootAlias_CopyArchivesTheBytes()
    {
        var real = Path.Combine(Path.GetTempPath(), "root-real-" + Path.GetRandomFileName());
        var alias = Path.Combine(Path.GetTempPath(), "root-alias-" + Path.GetRandomFileName());
        Directory.CreateDirectory(real);
        Link(alias, real);
        try
        {
            using var support = new TelemetryFixSupport(Parts(), alias, null);
            OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
            var body = TelemetryFixSupport.Body("alias-root");
            var passed = await support.Launch("s1", Path.Combine(support.Home, "arma3server_x64.exe"), body, true);

            await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
            await Task.Delay(1500);

            passed.Should().Be(Path.GetFullPath(alias));
            passed.Should().NotBe(Path.GetFullPath(real));
            support.ReadArchive(body).Should().Be(body);
            support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(alias)) Directory.Delete(alias);
            if (Directory.Exists(real)) Directory.Delete(real, true);
        }
    }

    private async Task ProveDeferred(string name, string env, string refused)
    {
        var home = Path.Combine(Path.GetTempPath(), name + Guid.NewGuid().ToString("N"));
        var config = Path.Combine(home, "spool");
        var profiles = Path.Combine(home, "profiles");
        var configs = Path.Combine(home, "configs");
        var missions = Path.Combine(home, "missions");
        var exe = Path.Combine(home, "arma3server_x64.exe");
        Directory.CreateDirectory(profiles);
        Directory.CreateDirectory(configs);
        Directory.CreateDirectory(missions);
        File.WriteAllText(exe, "stub");
        var previous = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", env);
        var released = new TaskCompletionSource();
        var alive = true;
        var envs = new List<string>();
        try
        {
            var service = new TelemetryService(
                new TelemetryMemoryIndex(),
                new ConfigurationBuilder().AddInMemoryCollection(
                                              new Dictionary<string, string>
                                              {
                                                  ["Telemetry:StorageRoot"] = Path.Combine(home, "store"),
                                                  ["Telemetry:StateRoot"] = Path.Combine(home, "state"),
                                                  ["Telemetry:SpoolRoot"] = config
                                              }
                                          )
                                          .Build()
            );
            var utilities = new Mock<IProcessUtilities>();
            utilities.Setup(x => x.LaunchManagedProcess(
                                It.IsAny<string>(),
                                It.IsAny<string>(),
                                It.IsAny<ProcessPriorityClass>(),
                                It.IsAny<IReadOnlyDictionary<string, string>>()
                            )
                     )
                     .Callback<string, string, ProcessPriorityClass, IReadOnlyDictionary<string, string>>((_, _, _, captured) =>
                         envs.Add(captured["UKSF_TELEMETRY_DIR"])
                     )
                     .Returns(42);
            utilities.Setup(x => x.IsProcessAlive(It.IsAny<int>())).Returns(() => alive);
            var variables = new Mock<IVariablesService>();
            variables.Setup(x => x.GetVariable("SERVER_PATH_PROFILES")).Returns(new DomainVariableItem { Item = profiles });
            variables.Setup(x => x.GetVariable("SERVER_PATH_CONFIGS")).Returns(new DomainVariableItem { Item = configs });
            variables.Setup(x => x.GetVariable("MISSIONS_PATH")).Returns(new DomainVariableItem { Item = missions });
            var helpers = new Mock<IGameServerHelpers>();
            helpers.Setup(x => x.ApiUrl).Returns("http://127.0.0.1:5500");
            var spec = new SyntheticLaunchSpec(
                "SynthProbe",
                "SynthProbe.cfg",
                "SynthProbe.VR",
                exe,
                3304,
                3305,
                [],
                "hostname=\"x\";",
                "version=54;",
                "",
                new Dictionary<string, string>(),
                HeadlessClients: 1,
                TelemetryServerId: "synth"
            );
            var launcher = new BoundLauncher(
                new SyntheticServerLauncher(utilities.Object, variables.Object, helpers.Object, new Mock<IUksfLogger>().Object, service),
                spec
            );
            DomainDevRun stored = null;
            var context = new Mock<IDevRunsContext>();
            context.Setup(x => x.Add(It.IsAny<DomainDevRun>())).Callback<DomainDevRun>(record => stored = record).Returns(Task.CompletedTask);
            context.Setup(x => x.GetSingle(It.IsAny<Func<DomainDevRun, bool>>())).Returns(() => stored);
            context.Setup(x => x.GetSingle(It.IsAny<string>())).Returns(() => stored);
            context.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, object>>>(), It.IsAny<object>()))
                   .Returns(Task.CompletedTask);
            context.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainDevRun>>())).Returns(Task.CompletedTask);
            var gate = new Mock<IArmaSyntheticLaunchGate>();
            gate.Setup(x => x.TryAcquire(It.IsAny<string>())).Returns(true);
            gate.Setup(x => x.Release()).Callback(() => released.TrySetResult());
            var dev = new DevRunService(launcher, context.Object, utilities.Object, gate.Object, variables.Object, new Mock<IUksfLogger>().Object, 2000, 30);

            var run = dev.Trigger("diag_log 1;", [], null, headlessClients: 1);
            await dev.AppendLogAsync(run.RunId, DevRunLauncher.MissionRunningLogLine);

            envs.Should().Equal(Path.GetFullPath(config), Path.GetFullPath(config));
            envs.Should().NotContain(Path.GetFullPath(refused));
        }
        finally
        {
            alive = false;
            Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", previous);
            try
            {
                await released.Task.WaitAsync(TimeSpan.FromSeconds(8));
            }
            catch (TimeoutException) { }

            if (Directory.Exists(home)) Directory.Delete(home, true);
        }
    }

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

    private static void Link(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            using var process = Process.Start(
                new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            );
            process.WaitForExit();
            if (process.ExitCode != 0) throw new IOException("mklink failed for " + link);
            return;
        }

        Directory.CreateSymbolicLink(link, target);
    }

    private sealed class BoundLauncher(SyntheticServerLauncher launcher, SyntheticLaunchSpec spec) : IDevRunLauncher
    {
        public SyntheticLaunchResult Launch(string runId, string sqf, IReadOnlyList<string> mods, string worldName = null, int headlessClients = 0) =>
            launcher.Launch(spec);

        public IReadOnlyList<string> CleanUpPreviousRuns() => [];
    }
}
