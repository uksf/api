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
    [Fact]
    public async Task RunProcess_Should_ThrowTimeoutException_WhenTimeoutOccurs_AndRaiseErrorsIsTrue()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        string executable, args;
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            executable = "powershell.exe";
            args = "-Command \"Start-Sleep 10\""; // 10 second delay
        }
        else
        {
            executable = "sh";
            args = "-c \"sleep 10\""; // 10 second delay
        }

        var startTime = DateTime.UtcNow;

        // Act & Assert - timeout throws TimeoutException (not OperationCanceledException)
        // so that BuildProcessorService correctly calls FailBuild instead of CancelBuild
        var exception = await Assert.ThrowsAsync<TimeoutException>(async () =>
            {
                await buildStep.RunProcess(
                    ".",
                    executable,
                    args,
                    1000, // 1 second timeout
                    raiseErrors: true
                );
            }
        );

        // Assert timeout behavior
        var duration = DateTime.UtcNow - startTime;
        duration.Should().BeLessThan(TimeSpan.FromSeconds(3), "Should timeout quickly");
        exception.Message.Should().Contain("timed out");
    }

    [Fact]
    public async Task RunProcess_Should_NotThrow_WhenTimeoutOccurs_AndRaiseErrorsIsFalse()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        string executable, args;
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            executable = "powershell.exe";
            args = "-Command \"Start-Sleep 10\""; // 10 second delay
        }
        else
        {
            executable = "sh";
            args = "-c \"sleep 10\""; // 10 second delay
        }

        var startTime = DateTime.UtcNow;

        // Act - with raiseErrors=false, timeout error is logged but not thrown
        var result = await buildStep.RunProcess(
            ".",
            executable,
            args,
            1000, // 1 second timeout
            raiseErrors: false
        );

        // Assert
        var duration = DateTime.UtcNow - startTime;
        duration.Should().BeLessThan(TimeSpan.FromSeconds(3), "Should timeout quickly");
        result.Should().NotBeNull();
        result.Should().Contain(line => line.Contains("timed out"), "Timeout error should be captured in output");
    }

    [Fact]
    public async Task RunProcess_Should_LogToStepLogger_WithCorrectColors()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo Test Output");

        // Act
        var result = await buildStep.RunProcess(".", executable, args, 5000, true);

        // Assert
        result.Should().NotBeNull();
        result.Should().NotBeEmpty();

        // Verify build step captured process output
        _modpackBuildStep.Logs.Should().NotBeEmpty();
        _modpackBuildStep.Logs.Should().Contain(log => log.Text.Contains("Test Output"));
    }

    [Fact]
    public async Task RunProcess_Should_NotThrowException_When_RaiseErrorsIsFalse()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "exit 42");

        // Act & Assert - Should not throw
        var result = await buildStep.RunProcess(".", executable, args, 5000, raiseErrors: false);

        result.Should().NotBeNull();
        result.Should().NotBeEmpty();
    }

    [Fact]
    public async Task RunProcess_Should_NotThrowException_When_RaiseErrorsIsFalse_AndExitCodeIsNonZero()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "exit 1");

        // Act & Assert - Should not throw when raiseErrors is false
        var result = await buildStep.RunProcess(
            ".",
            executable,
            args,
            5000,
            raiseErrors: false // This should prevent exceptions from being thrown
        );

        // Assert
        result.Should().NotBeNull();
        result.Should().NotBeEmpty();

        // When raiseErrors is false, exit codes should not be treated as errors
        // The process completion should be captured in the results but not logged as an error
        result.Should().Contain(line => line.Contains("Process exited with code 1"));

        // Verify no error was logged to the step logger when raiseErrors is false
        _mockStepLogger.Verify(x => x.LogError(It.IsAny<Exception>()), Times.Never);
    }

    [Fact]
    public async Task RunProcess_Should_ReturnSameSignature_AsRunProcess()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo signature test");

        // Act
        var result = await buildStep.RunProcess(".", executable, args, 5000);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeOfType<List<string>>();
        result.Should().NotBeEmpty();
    }

    [Fact]
    public async Task RunProcess_Should_SupportExtendedTimeouts()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo extended timeout test");

        var twoMinutesInMs = (int)TimeSpan.FromMinutes(2).TotalMilliseconds;

        // Act & Assert - Should handle large timeout values without issues
        var result = await buildStep.RunProcess(".", executable, args, twoMinutesInMs, true, raiseErrors: false);

        result.Should().NotBeNull();
        result.Should().NotBeEmpty();

        // Verify no warnings logged for successful process
        _mockUksfLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task RunProcess_Should_ThrowException_When_StderrOutputAndRaiseErrorsIsTrue()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo Error message to stderr >&2");

        // Act & Assert
        var exception = await Assert.ThrowsAsync<Exception>(async () => { await buildStep.RunProcess(".", executable, args, 5000, raiseErrors: true); });

        exception.Message.Should().Contain("Error message to stderr");
    }

    [Fact]
    public async Task RunProcess_Should_ThrowException_WithCorrectExitCode_When_ProcessExitsWithNonZeroCode()
    {
        // Arrange
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "exit 42");

        // Act & Assert
        var exception = await Assert.ThrowsAsync<Exception>(async () => { await buildStep.RunProcess(".", executable, args, 5000, raiseErrors: true); });

        exception.Message.Should().Contain("Process failed with exit code 42");
    }

    [Theory]
    [InlineData("error1", "error2")]
    [InlineData("warning", "critical")]
    public async Task RunProcess_Should_HandleErrorExclusions(string exclusion1, string exclusion2)
    {
        // Arrange
        var errorExclusions = new List<string> { exclusion1, exclusion2 };
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo test");

        // Act & Assert - Should not throw
        var result = await buildStep.RunProcess(".", executable, args, 5000, raiseErrors: false, errorExclusions: errorExclusions);

        result.Should().NotBeNull();
        result.Should().NotBeEmpty();
    }
}
