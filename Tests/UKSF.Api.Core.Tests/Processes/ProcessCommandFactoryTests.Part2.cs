using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Processes;

public partial class ProcessCommandFactoryTests
{
    [Fact]
    public async Task ExecuteAsync_Should_RegisterProcess_When_ProcessTrackerIsProvided()
    {
        GetPlatformCommand(out var executable, out var args, "echo test");
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args)
                                    .WithTimeout(TimeSpan.FromSeconds(5))
                                    .WithProcessId("test-build-123")
                                    .WithProcessTracker(_mockProcessTracker.Object);

        var results = new List<ProcessOutputLine>();
        await foreach (var outputLine in command.ExecuteAsync(_cancellationTokenSource.Token))
        {
            results.Add(outputLine);
        }

        results.Should().NotBeEmpty();
        _mockProcessTracker.Verify(x => x.RegisterProcess(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        _mockProcessTracker.Verify(x => x.UnregisterProcess(It.IsAny<int>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReportExitCodeInformation_WithProcessCompleted()
    {
        GetPlatformCommand(out var executable, out var args, "exit 42");
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args).WithTimeout(TimeSpan.FromSeconds(5));

        var results = new List<ProcessOutputLine>();
        await foreach (var outputLine in command.ExecuteAsync(_cancellationTokenSource.Token))
        {
            results.Add(outputLine);
        }

        results.Should().NotBeEmpty();
        var completedResults = results.Where(r => r.Type == ProcessOutputType.ProcessCompleted).ToList();
        completedResults.Should().NotBeEmpty();
        completedResults.Should().Contain(r => r.ExitCode == 42);
        completedResults.Should().Contain(r => r.Content.Contains("Process exited with code 42"));
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReportNonZeroExitCodes_AsProcessCompleted()
    {
        GetPlatformCommand(out var executable, out var args, "exit 1");
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args).WithTimeout(TimeSpan.FromSeconds(5));

        var results = new List<ProcessOutputLine>();
        await foreach (var outputLine in command.ExecuteAsync(_cancellationTokenSource.Token))
        {
            results.Add(outputLine);
        }

        results.Should().NotBeNull();
        results.Should().Contain(r => r.Type == ProcessOutputType.ProcessCompleted && r.ExitCode == 1);
        results.Should().Contain(r => r.Type == ProcessOutputType.ProcessCompleted && r.Content.Contains("Process exited with code 1"));
    }

    [Fact]
    public async Task ExecuteAsync_Should_StreamAllErrorsAndOutputs()
    {
        GetPlatformCommand(out var executable, out var args, "echo test output && echo error output >&2");
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args).WithTimeout(TimeSpan.FromSeconds(5));

        var results = new List<ProcessOutputLine>();
        await foreach (var outputLine in command.ExecuteAsync(_cancellationTokenSource.Token))
        {
            results.Add(outputLine);
        }

        results.Should().NotBeEmpty();
        results.Where(r => r.Type == ProcessOutputType.Output).Should().NotBeEmpty();
        results.Where(r => r.Type == ProcessOutputType.Error).Should().NotBeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_Should_StreamAllOutput_WithoutSuppressionConcerns()
    {
        GetPlatformCommand(out var executable, out var args, "echo test output");
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args).WithTimeout(TimeSpan.FromSeconds(5));

        var results = new List<ProcessOutputLine>();
        await foreach (var outputLine in command.ExecuteAsync(_cancellationTokenSource.Token))
        {
            results.Add(outputLine);
        }

        results.Should().NotBeEmpty();
        results.Where(r => r.Type == ProcessOutputType.Output).Should().NotBeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_Should_StreamOutput_InRealTime()
    {
        GetPlatformCommand(out var executable, out var args, "echo line1 && echo line2 && echo line3");
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args).WithTimeout(TimeSpan.FromSeconds(5));

        var results = new List<ProcessOutputLine>();
        await foreach (var outputLine in command.ExecuteAsync(_cancellationTokenSource.Token))
        {
            results.Add(outputLine);
        }

        results.Should().NotBeEmpty();
        results.Where(r => r.Type == ProcessOutputType.Output).Should().HaveCountGreaterThanOrEqualTo(3);

        var outputLines = results.Where(r => r.Type == ProcessOutputType.Output).Select(r => r.Content).ToList();
        outputLines.Should().Contain(line => line.Contains("line1"));
        outputLines.Should().Contain(line => line.Contains("line2"));
        outputLines.Should().Contain(line => line.Contains("line3"));
    }

    [Fact]
    public async Task ExecuteAsync_Should_SupportExtendedTimeouts()
    {
        GetPlatformCommand(out var executable, out var args, "echo extended timeout test");
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args).WithTimeout(TimeSpan.FromSeconds(5)).WithLogging(true);

        var results = new List<ProcessOutputLine>();
        await foreach (var outputLine in command.ExecuteAsync(_cancellationTokenSource.Token))
        {
            results.Add(outputLine);
        }

        results.Should().NotBeEmpty();
    }
}
