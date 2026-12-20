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
        // Setup default behavior for BUILD_FORCE_LOGS variable
        var buildForceLogsVariable = new DomainVariableItem { Key = "BUILD_FORCE_LOGS", Item = false };
        _mockVariablesService.Setup(x => x.GetVariable("BUILD_FORCE_LOGS")).Returns(buildForceLogsVariable);

        // Setup default behavior for BUILD_STATE_UPDATE_INTERVAL variable
        var buildStateUpdateIntervalVariable = new DomainVariableItem { Key = "BUILD_STATE_UPDATE_INTERVAL", Item = 1.0 };
        _mockVariablesService.Setup(x => x.GetVariable("BUILD_STATE_UPDATE_INTERVAL")).Returns(buildStateUpdateIntervalVariable);

        // Set up process service to return a real ProcessCommand that can be controlled
        _mockProcessService.Setup(x => x.CreateCommand(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                           .Returns((string executable, string workingDir, string args) =>
                                        new ProcessCommand(_mockUksfLogger.Object, executable, workingDir, args)
                           );
    }

    [Fact]
    public async Task RunProcess_Should_CaptureOutputCorrectly()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo Output Line");

        // Act
        var result = await buildStep.RunProcess(".", executable, args, 5000, true, raiseErrors: false);

        // Assert
        result.Should().NotBeNull();
        result.Should().NotBeEmpty();
        result.Should().HaveCountGreaterThanOrEqualTo(1); // Should capture at least one output
        result.Should().Contain(line => line.Contains("Output"));

        // Verify build step captured process output
        _modpackBuildStep.Logs.Should().NotBeEmpty();
        _modpackBuildStep.Logs.Should().Contain(log => log.Text.Contains("Output"));

        _mockUksfLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task RunProcess_Should_HandleCancellation_When_CancellationTokenIsTriggered()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        var preCancelledTokenSource = new CancellationTokenSource();
        await preCancelledTokenSource.CancelAsync(); // Pre-cancel the token

        InitializeBuildStep(buildStep, preCancelledTokenSource);

        GetPlatformCommand(out var executable, out var args, "echo cancellation test");

        // Act & Assert
        // With a pre-cancelled token, we expect a TaskCanceledException
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            {
                await buildStep.RunProcess(".", executable, args, 5000, true, raiseErrors: false);
            }
        );
    }

    [Fact]
    public async Task RunProcess_Should_HandleErrorSilently_When_ErrorSilentlyIsTrue()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "exit 1");

        // Act
        var result = await buildStep.RunProcess(".", executable, args, 5000, raiseErrors: false, errorSilently: true);

        // Assert
        result.Should().NotBeNull();
        result.Should().NotBeEmpty();
        _mockStepLogger.Verify(x => x.LogError(It.IsAny<Exception>()), Times.Never);
    }

    [Fact]
    public async Task RunProcess_Should_HandleFailingCommandWithErrorOutput_WithoutHanging()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo Error output to stderr >&2 && exit 1");

        var startTime = DateTime.UtcNow;

        // Act
        var result = await buildStep.RunProcess(
            ".",
            executable,
            args,
            10000, // 10 seconds
            true,
            raiseErrors: false
        );

        // Assert
        var duration = DateTime.UtcNow - startTime;

        // The process should complete without hanging (much faster than timeout)
        duration.Should().BeLessThan(TimeSpan.FromSeconds(5), "Process should not hang and should complete quickly");

        result.Should().NotBeNull("Result should not be null even when process fails");
        result.Should().NotBeEmpty();

        // Verify that the process was properly tracked and cleaned up
        _mockProcessTracker.Verify(x => x.RegisterProcess(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        _mockProcessTracker.Verify(x => x.UnregisterProcess(It.IsAny<int>()), Times.Once);

        // Verify that failure logging occurred for non-zero exit code
        _mockUksfLogger.Verify(x => x.LogWarning(It.Is<string>(s => s.Contains("non-zero code"))), Times.Once);
    }

    [Fact]
    public async Task RunProcess_Should_HandleIgnoreErrorGates()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo test");

        // Act & Assert - Should not throw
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
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo test output");

        // Act
        var result = await buildStep.RunProcess(".", executable, args, 5000, suppressOutput: true);

        // Assert
        result.Should().NotBeNull();
        result.Should().NotBeEmpty();
        // With suppressOutput, StepLogger.Log should not be called for standard output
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

    // Test implementation of BuildStep that exposes RunProcess as public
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
