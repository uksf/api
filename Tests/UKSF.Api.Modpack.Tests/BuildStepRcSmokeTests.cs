using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.BuildProcess.Steps.Common;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using Xunit;

namespace UKSF.Api.Modpack.Tests;

public class BuildStepRcSmokeTests : IDisposable
{
    private readonly string _armaRun = Path.Combine(Path.GetTempPath(), $"uksf-arma-run-{Guid.NewGuid():N}");
    private readonly string _sources = Path.Combine(Path.GetTempPath(), $"uksf-sources-{Guid.NewGuid():N}");

    private readonly string[] _mods =
    [
        Path.Combine(Path.GetTempPath(), "rc", "Repo", "@ace"),
        Path.Combine(Path.GetTempPath(), "rc", "Repo", "@uksf")
    ];

    private readonly CancellationTokenSource _cancellation = new();
    private readonly List<(string Executable, string WorkingDirectory, string Args)> _commands = [];
    private readonly Mock<IGameServersService> _gameServers = new();
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly Mock<IVariablesService> _variables = new();
    private Func<string, ProcessCommand> _makeCommand;

    public BuildStepRcSmokeTests()
    {
        Directory.CreateDirectory(_armaRun);
        SetVariable("BUILD_STATE_UPDATE_INTERVAL", 1.0);
        SetVariable("BUILD_PATH_ARMA_RUN", _armaRun);
        SetVariable("BUILD_PATH_SOURCES", _sources);
        _gameServers.Setup(x => x.GetEnvironmentMods(GameEnvironment.Rc))
                    .Returns(_mods.Select(path => new GameServerMod { Name = Path.GetFileName(path), Path = path }).ToList());
        _makeCommand = workingDirectory => ExitProcess.EchoThenExit(_logger.Object, workingDirectory, "PASS", 0);
    }

    public void Dispose()
    {
        _cancellation.Dispose();
        if (Directory.Exists(_armaRun))
        {
            Directory.Delete(_armaRun, true);
        }
    }

    [Fact]
    public async Task Process_RunsTheApiSuite_WithTheRcModPaths()
    {
        var step = CreateStep(out var buildStep);

        await step.Setup();
        await step.Process();

        _commands.Should().ContainSingle().Which.Should().Be(("node", _armaRun, ExpectedArguments()));
        _gameServers.Verify(x => x.GetEnvironmentMods(GameEnvironment.Rc), Times.Once);
        buildStep.Logs.Should().Contain(log => log.Text == "PASS");
    }

    [Fact]
    public async Task Exit0_PassesTheBuild()
    {
        var (processor, builds, build, step) = Processor();

        await processor.ProcessBuildWithErrorHandling(build, _cancellation);

        _commands.Should().ContainSingle();
        builds.Verify(x => x.SucceedBuild(build), Times.Once);
        builds.Verify(x => x.FailBuild(It.IsAny<DomainModpackBuild>()), Times.Never);
        step.BuildResult.Should().Be(ModpackBuildResult.Success);
    }

    [Fact]
    public async Task Exit0WithStderrWarning_PassesTheBuild()
    {
        var (processor, builds, build, step) = Processor();
        _makeCommand = workingDirectory => ExitProcess.WarnOnStderr(_logger.Object, workingDirectory, 0);

        await processor.ProcessBuildWithErrorHandling(build, _cancellation);

        _commands.Should().ContainSingle();
        builds.Verify(x => x.SucceedBuild(build), Times.Once);
        builds.Verify(x => x.FailBuild(It.IsAny<DomainModpackBuild>()), Times.Never);
        step.BuildResult.Should().Be(ModpackBuildResult.Success);
    }

    [Fact]
    public async Task Exit1_FailsTheBuild()
    {
        var (processor, builds, build, step) = Processor();
        _makeCommand = workingDirectory => ExitProcess.EchoThenExit(_logger.Object, workingDirectory, "FAIL", 1);

        await processor.ProcessBuildWithErrorHandling(build, _cancellation);

        _commands.Should().ContainSingle();
        builds.Verify(x => x.FailBuild(build), Times.Once);
        builds.Verify(x => x.SucceedBuild(It.IsAny<DomainModpackBuild>()), Times.Never);
        builds.Verify(x => x.CancelBuild(It.IsAny<DomainModpackBuild>()), Times.Never);
        step.BuildResult.Should().Be(ModpackBuildResult.Failed);
        step.Logs.Should().Contain(log => log.Text.Contains("exit code 1"));
    }

    [Fact]
    public async Task MissingRunnerPath_FailsTheBuildAndNamesTheVariable()
    {
        var (processor, builds, build, step) = Processor();
        _variables.Setup(x => x.GetVariable("BUILD_PATH_ARMA_RUN")).Returns(new DomainVariableItem { Key = "BUILD_PATH_ARMA_RUN" });

        await processor.ProcessBuildWithErrorHandling(build, _cancellation);

        _commands.Should().BeEmpty();
        builds.Verify(x => x.FailBuild(build), Times.Once);
        step.BuildResult.Should().Be(ModpackBuildResult.Failed);
        step.Logs.Should().Contain(log => log.Text.Contains("BUILD_PATH_ARMA_RUN"));
    }

    [Fact]
    public async Task Process_KeepsPathsWithSpacesAsSingleArguments()
    {
        var spacedArmaRun = Path.Combine(Path.GetTempPath(), $"uksf arma run {Guid.NewGuid():N}");
        var spacedSources = Path.Combine(Path.GetTempPath(), $"uksf sources {Guid.NewGuid():N}");
        string[] spacedMods =
        [
            Path.Combine(Path.GetTempPath(), "rc repo", "@ace"),
            Path.Combine(Path.GetTempPath(), "rc repo", "@uksf")
        ];
        Directory.CreateDirectory(spacedArmaRun);
        try
        {
            SetVariable("BUILD_PATH_ARMA_RUN", spacedArmaRun);
            SetVariable("BUILD_PATH_SOURCES", spacedSources);
            _gameServers.Setup(x => x.GetEnvironmentMods(GameEnvironment.Rc))
                        .Returns(spacedMods.Select(path => new GameServerMod { Name = Path.GetFileName(path), Path = path }).ToList());
            var step = CreateStep(out _);

            await step.Setup();
            await step.Process();

            var args = _commands.Should().ContainSingle().Subject.Args;
            LinuxProcesses.SplitArguments(args)
                          .Should()
                          .Equal(
                              Path.Combine(spacedArmaRun, "app", "bin", "arma-run.js"),
                              "suite",
                              Path.Combine(spacedSources, "modpack", "tests", "rc-smoke"),
                              "--config",
                              Path.Combine(spacedArmaRun, "config.json"),
                              "--mode",
                              "api",
                              "--deadline",
                              "1020",
                              "--mod",
                              string.Join(',', spacedMods)
                          );
        }
        finally
        {
            if (Directory.Exists(spacedArmaRun))
            {
                Directory.Delete(spacedArmaRun, true);
            }
        }
    }

    private string ExpectedArguments()
    {
        var script = Path.Combine(_armaRun, "app", "bin", "arma-run.js");
        var suite = Path.Combine(_sources, "modpack", "tests", "rc-smoke");
        var config = Path.Combine(_armaRun, "config.json");
        return $"\"{script}\" suite \"{suite}\" --config \"{config}\" --mode api --deadline 1020 --mod \"{string.Join(',', _mods)}\"";
    }

    private (BuildProcessorService Processor, Mock<IBuildsService> Builds, DomainModpackBuild Build, ModpackBuildStep Step) Processor()
    {
        var smoke = CreateStep(out var step);
        var steps = new Mock<IBuildStepService>();
        steps.Setup(x => x.ResolveBuildStep(BuildStepRcSmoke.Name)).Returns(smoke);
        var build = new DomainModpackBuild
        {
            Id = "rc-1",
            Environment = GameEnvironment.Rc,
            Steps = [step],
            EnvironmentVariables = []
        };
        var builds = new Mock<IBuildsService>();
        builds.Setup(x => x.SetBuildRunning(It.IsAny<DomainModpackBuild>())).Returns(Task.CompletedTask);
        builds.Setup(x => x.UpdateBuild(It.IsAny<DomainModpackBuild>(), It.IsAny<UpdateDefinition<DomainModpackBuild>>())).Returns(Task.CompletedTask);
        builds.Setup(x => x.UpdateBuildStep(It.IsAny<DomainModpackBuild>(), It.IsAny<ModpackBuildStep>())).ReturnsAsync(true);
        builds.Setup(x => x.SucceedBuild(It.IsAny<DomainModpackBuild>())).ReturnsAsync(BuildFinishOutcome.Finished);
        builds.Setup(x => x.FailBuild(It.IsAny<DomainModpackBuild>())).ReturnsAsync(BuildFinishOutcome.Finished);
        builds.Setup(x => x.CancelBuild(It.IsAny<DomainModpackBuild>())).ReturnsAsync(BuildFinishOutcome.Finished);
        var processor = new BuildProcessorService(Services(), steps.Object, builds.Object, _logger.Object);
        return (processor, builds, build, step);
    }

    private BuildStepRcSmoke CreateStep(out ModpackBuildStep buildStep)
    {
        buildStep = new ModpackBuildStep(BuildStepRcSmoke.Name);
        var step = new BuildStepRcSmoke();
        var build = new DomainModpackBuild
        {
            Id = "rc-1",
            Environment = GameEnvironment.Rc,
            EnvironmentVariables = []
        };
        step.Init(Services(), _logger.Object, build, buildStep, _ => Task.CompletedTask, () => Task.CompletedTask, _cancellation);
        return step;
    }

    private ServiceProvider Services()
    {
        return new ServiceCollection().AddSingleton(_variables.Object)
                                      .AddSingleton(_gameServers.Object)
                                      .AddSingleton(ProcessFactory())
                                      .AddSingleton(new Mock<IBuildProcessTracker>().Object)
                                      .BuildServiceProvider();
    }

    private IProcessCommandFactory ProcessFactory()
    {
        var factory = new Mock<IProcessCommandFactory>();
        factory.Setup(x => x.CreateCommand(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
               .Returns((string executable, string workingDirectory, string args) =>
                   {
                       _commands.Add((executable, workingDirectory, args));
                       return _makeCommand(workingDirectory);
                   }
               );
        return factory.Object;
    }

    private void SetVariable(string key, object value)
    {
        _variables.Setup(x => x.GetVariable(key)).Returns(new DomainVariableItem { Key = key, Item = value });
    }
}
