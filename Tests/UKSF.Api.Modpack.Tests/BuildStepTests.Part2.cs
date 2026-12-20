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
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        string executable, args;
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            executable = "powershell.exe";
            args = "-Command \"Start-Sleep 10\"";
        }
        else
        {
            executable = "sh";
            args = "-c \"sleep 10\"";
        }

        var startTime = DateTime.UtcNow;

        var exception = await Assert.ThrowsAsync<TimeoutException>(async () => { await buildStep.RunProcess(".", executable, args, 1000, raiseErrors: true); });

        var duration = DateTime.UtcNow - startTime;
        duration.Should().BeLessThan(TimeSpan.FromSeconds(3), "Should timeout quickly");
        exception.Message.Should().Contain("timed out");
    }

    [Fact]
    public async Task RunProcess_Should_NotThrow_WhenTimeoutOccurs_AndRaiseErrorsIsFalse()
    {
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        string executable, args;
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            executable = "powershell.exe";
            args = "-Command \"Start-Sleep 10\"";
        }
        else
        {
            executable = "sh";
            args = "-c \"sleep 10\"";
        }

        var startTime = DateTime.UtcNow;

        var result = await buildStep.RunProcess(".", executable, args, 1000, raiseErrors: false);

        var duration = DateTime.UtcNow - startTime;
        duration.Should().BeLessThan(TimeSpan.FromSeconds(3), "Should timeout quickly");
        result.Should().NotBeNull();
        result.Should().Contain(line => line.Contains("timed out"), "Timeout error should be captured in output");
    }

    [Fact]
    public async Task RunProcess_Should_LogToStepLogger_WithCorrectColors()
    {
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo Test Output");

        var result = await buildStep.RunProcess(".", executable, args, 5000, true);

        result.Should().NotBeNull();
        result.Should().NotBeEmpty();

        _modpackBuildStep.Logs.Should().NotBeEmpty();
        _modpackBuildStep.Logs.Should().Contain(log => log.Text.Contains("Test Output"));
    }

    [Fact]
    public async Task RunProcess_Should_NotThrowException_When_RaiseErrorsIsFalse()
    {
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "exit 42");

        var result = await buildStep.RunProcess(".", executable, args, 5000, raiseErrors: false);

        result.Should().NotBeNull();
        result.Should().NotBeEmpty();
    }

    [Fact]
    public async Task RunProcess_Should_NotThrowException_When_RaiseErrorsIsFalse_AndExitCodeIsNonZero()
    {
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "exit 1");

        var result = await buildStep.RunProcess(".", executable, args, 5000, raiseErrors: false);

        result.Should().NotBeNull();
        result.Should().NotBeEmpty();

        result.Should().Contain(line => line.Contains("Process exited with code 1"));

        _mockStepLogger.Verify(x => x.LogError(It.IsAny<Exception>()), Times.Never);
    }

    [Fact]
    public async Task RunProcess_Should_ReturnSameSignature_AsRunProcess()
    {
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo signature test");

        var result = await buildStep.RunProcess(".", executable, args, 5000);

        result.Should().NotBeNull();
        result.Should().BeOfType<List<string>>();
        result.Should().NotBeEmpty();
    }

    [Fact]
    public async Task RunProcess_Should_SupportExtendedTimeouts()
    {
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo extended timeout test");

        var twoMinutesInMs = (int)TimeSpan.FromMinutes(2).TotalMilliseconds;

        var result = await buildStep.RunProcess(".", executable, args, twoMinutesInMs, true, raiseErrors: false);

        result.Should().NotBeNull();
        result.Should().NotBeEmpty();

        _mockUksfLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task RunProcess_Should_ThrowException_When_StderrOutputAndRaiseErrorsIsTrue()
    {
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo Error message to stderr >&2");

        var exception = await Assert.ThrowsAsync<Exception>(async () => { await buildStep.RunProcess(".", executable, args, 5000, raiseErrors: true); });

        exception.Message.Should().Contain("Error message to stderr");
    }

    [Fact]
    public async Task RunProcess_Should_ThrowException_WithCorrectExitCode_When_ProcessExitsWithNonZeroCode()
    {
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "exit 42");

        var exception = await Assert.ThrowsAsync<Exception>(async () => { await buildStep.RunProcess(".", executable, args, 5000, raiseErrors: true); });

        exception.Message.Should().Contain("Process failed with exit code 42");
    }

    [Theory]
    [InlineData("error1", "error2")]
    [InlineData("warning", "critical")]
    public async Task RunProcess_Should_HandleErrorExclusions(string exclusion1, string exclusion2)
    {
        var errorExclusions = new List<string> { exclusion1, exclusion2 };
        var buildStep = CreateTestBuildStep();
        InitializeBuildStep(buildStep);

        GetPlatformCommand(out var executable, out var args, "echo test");

        var result = await buildStep.RunProcess(".", executable, args, 5000, raiseErrors: false, errorExclusions: errorExclusions);

        result.Should().NotBeNull();
        result.Should().NotBeEmpty();
    }
}
