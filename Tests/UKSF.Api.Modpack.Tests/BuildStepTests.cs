using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.BuildProcess.Steps;
using UKSF.Api.Modpack.Models;
using Xunit;

namespace UKSF.Api.Modpack.Tests;

public partial class BuildStepTests
{
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly Mock<IProcessCommandFactory> _mockProcessService = new();
    private readonly Mock<IBuildProcessTracker> _mockProcessTracker = new();
    private readonly Mock<IStepLogger> _mockStepLogger = new();
    private readonly Mock<IUksfLogger> _mockUksfLogger = new();
    private readonly Mock<IVariablesService> _mockVariablesService = new();
    private ModpackBuildStep _modpackBuildStep;

    public BuildStepTests()
    {
        var buildForceLogsVariable = new DomainVariableItem { Key = "BUILD_FORCE_LOGS", Item = false };
        _mockVariablesService.Setup(x => x.GetVariable("BUILD_FORCE_LOGS")).Returns(buildForceLogsVariable);

        var buildStateUpdateIntervalVariable = new DomainVariableItem { Key = "BUILD_STATE_UPDATE_INTERVAL", Item = 1.0 };
        _mockVariablesService.Setup(x => x.GetVariable("BUILD_STATE_UPDATE_INTERVAL")).Returns(buildStateUpdateIntervalVariable);

        _mockProcessService.Setup(x => x.CreateCommand(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                           .Returns((string executable, string workingDir, string args) =>
                                        new ProcessCommand(_mockUksfLogger.Object, executable, workingDir, args)
                           );
    }

    [Fact]
    public async Task RunProcess_Should_CaptureOutputCorrectly()
    {
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo Output Line");

        var result = await buildStep.RunProcess(".", executable, args, 5000, true, raiseErrors: false);

        result.Should().NotBeNull();
        result.Should().NotBeEmpty();
        result.Should().HaveCountGreaterThanOrEqualTo(1);
        result.Should().Contain(line => line.Contains("Output"));

        _modpackBuildStep.Logs.Should().NotBeEmpty();
        _modpackBuildStep.Logs.Should().Contain(log => log.Text.Contains("Output"));

        _mockUksfLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task RunProcess_Should_HandleCancellation_When_CancellationTokenIsTriggered()
    {
        var buildStep = CreateTestBuildStep();
        var preCancelledTokenSource = new CancellationTokenSource();
        await preCancelledTokenSource.CancelAsync();

        InitializeBuildStep(buildStep, preCancelledTokenSource);

        GetPlatformCommand(out var executable, out var args, "echo cancellation test");

        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            {
                await buildStep.RunProcess(".", executable, args, 5000, true, raiseErrors: false);
            }
        );
    }

    [Fact]
    public async Task RunProcess_Should_HandleErrorSilently_When_ErrorSilentlyIsTrue()
    {
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "exit 1");

        var result = await buildStep.RunProcess(".", executable, args, 5000, raiseErrors: false, errorSilently: true);

        result.Should().NotBeNull();
        result.Should().NotBeEmpty();
        _mockStepLogger.Verify(x => x.LogError(It.IsAny<Exception>()), Times.Never);
    }

    [Fact]
    public async Task RunProcess_Should_HandleFailingCommandWithErrorOutput_WithoutHanging()
    {
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo Error output to stderr >&2 && exit 1");

        var startTime = DateTime.UtcNow;

        var result = await buildStep.RunProcess(".", executable, args, 10000, true, raiseErrors: false);

        var duration = DateTime.UtcNow - startTime;

        duration.Should().BeLessThan(TimeSpan.FromSeconds(5), "Process should not hang and should complete quickly");

        result.Should().NotBeNull("Result should not be null even when process fails");
        result.Should().NotBeEmpty();

        _mockProcessTracker.Verify(x => x.RegisterProcess(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        _mockProcessTracker.Verify(x => x.UnregisterProcess(It.IsAny<int>()), Times.Once);

        _mockUksfLogger.Verify(x => x.LogWarning(It.Is<string>(s => s.Contains("non-zero code"))), Times.Once);
    }

    [Fact]
    public async Task RunProcess_Should_HandleIgnoreErrorGates()
    {
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo test");

        var result = await buildStep.RunProcess(
            ".",
            executable,
            args,
            5000,
            raiseErrors: false,
            ignoreErrorGateOpen: "START_IGNORE",
            ignoreErrorGateClose: "END_IGNORE"
        );

        result.Should().NotBeNull();
        result.Should().NotBeEmpty();
    }

    [Fact]
    public async Task RunProcess_Should_HandleSuppressOutput()
    {
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo test output");

        var result = await buildStep.RunProcess(".", executable, args, 5000, suppressOutput: true);

        result.Should().NotBeNull();
        result.Should().NotBeEmpty();
        _mockStepLogger.Verify(x => x.Log(It.Is<string>(s => s.Contains("test output")), It.IsAny<string>()), Times.Never);
    }

    private TestBuildStep CreateTestBuildStep()
    {
        return new TestBuildStep();
    }

    private void InitializeBuildStep(TestBuildStep buildStep, CancellationTokenSource cancellationTokenSource = null)
    {
        var serviceProvider = CreateServiceProvider();
        var modpackBuild = new DomainModpackBuild
        {
            Id = "test-build-123",
            Environment = GameEnvironment.Development,
            EnvironmentVariables = new Dictionary<string, object>()
        };
        _modpackBuildStep = new ModpackBuildStep("Test Step") { Logs = new List<ModpackBuildStepLogItem>() };

        buildStep.Init(
            serviceProvider,
            _mockUksfLogger.Object,
            modpackBuild,
            _modpackBuildStep,
            async _ => await Task.CompletedTask,
            async () => await Task.CompletedTask,
            cancellationTokenSource ?? _cancellationTokenSource
        );
    }

    private IServiceProvider CreateServiceProvider()
    {
        var services = new ServiceCollection();

        services.AddSingleton(_mockVariablesService.Object);
        services.AddSingleton(_mockProcessService.Object);
        services.AddSingleton(_mockProcessTracker.Object);

        return services.BuildServiceProvider();
    }

    private static void GetPlatformCommand(out string executable, out string args, string command)
    {
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            executable = "cmd.exe";
            args = $"/c \"{command}\"";
        }
        else
        {
            executable = "sh";
            args = $"-c \"{command}\"";
        }
    }

    private class TestBuildStep : BuildStep
    {
        public new async Task<List<string>> RunProcess(
            string workingDirectory,
            string executable,
            string args,
            int timeout,
            bool log = false,
            bool suppressOutput = false,
            bool raiseErrors = true,
            bool errorSilently = false,
            List<string> errorExclusions = null,
            string ignoreErrorGateClose = "",
            string ignoreErrorGateOpen = "",
            bool redirectStderrToOutput = false
        )
        {
            return await base.RunProcess(
                workingDirectory,
                executable,
                args,
                timeout,
                log,
                suppressOutput,
                raiseErrors,
                errorSilently,
                errorExclusions,
                ignoreErrorGateClose,
                ignoreErrorGateOpen
            );
        }
    }
}
