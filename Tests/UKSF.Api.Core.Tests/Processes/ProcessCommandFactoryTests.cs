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
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly Mock<IProcessTracker> _mockProcessTracker = new();
    private readonly Mock<IUksfLogger> _mockUksfLogger = new();
    private readonly Mock<IVariablesService> _mockVariablesService = new();

    public ProcessCommandFactoryTests()
    {
        _mockVariablesService.Setup(x => x.GetVariable("BUILD_FORCE_LOGS")).Returns(new DomainVariableItem { Key = "BUILD_FORCE_LOGS", Item = false });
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

    private static string SleepCommand(int seconds)
    {
        return Environment.OSVersion.Platform == PlatformID.Win32NT ? $"powershell.exe -Command \"Start-Sleep {seconds}\"" : $"sleep {seconds}";
    }

    [Fact]
    public async Task ExecuteAsync_Should_CaptureOutputCorrectly()
    {
        GetPlatformCommand(out var executable, out var args, "echo Output Line");
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args).WithTimeout(TimeSpan.FromSeconds(5)).WithLogging(true);

        var results = new List<ProcessOutputLine>();
        await foreach (var outputLine in command.ExecuteAsync(_cancellationTokenSource.Token))
        {
            results.Add(outputLine);
        }

        results.Should().NotBeNull();
        results.Should().NotBeEmpty();
        results.Should().HaveCountGreaterThanOrEqualTo(1);
        results.Should().Contain(line => line.Content.Contains("Output"));
    }

    [Fact]
    public async Task ExecuteAsync_Should_CreateExceptionForStderrOutput()
    {
        GetPlatformCommand(out var executable, out var args, "echo Error message to stderr >&2");
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args).WithTimeout(TimeSpan.FromSeconds(5));

        var results = new List<ProcessOutputLine>();
        await foreach (var outputLine in command.ExecuteAsync(_cancellationTokenSource.Token))
        {
            results.Add(outputLine);
        }

        results.Should().NotBeEmpty();
        var errorLines = results.Where(r => r.Type == ProcessOutputType.Error).ToList();
        errorLines.Should().NotBeEmpty("Should capture stderr output as error");

        var stderrLine = errorLines.First(line => line.Content.Contains("Error message to stderr"));
        stderrLine.Exception.Should().BeNull("Stderr lines should not allocate an Exception; the content is in the Content property");
    }

    [Fact]
    public async Task ExecuteAsync_Should_HandleCancellation_When_CancellationTokenIsTriggered()
    {
        var preCancelledTokenSource = new CancellationTokenSource();
        await preCancelledTokenSource.CancelAsync();

        GetPlatformCommand(out var executable, out var args, "echo cancellation test");
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args).WithTimeout(TimeSpan.FromSeconds(5));

        await Assert.ThrowsAsync<TaskCanceledException>(async () =>
            {
                await foreach (var _ in command.ExecuteAsync(preCancelledTokenSource.Token)) { }
            }
        );
    }

    [Fact]
    public async Task ExecuteAsync_Should_HandleFailingCommandWithErrorOutput_WithoutHanging()
    {
        GetPlatformCommand(out var executable, out var args, "echo Error output to stderr >&2 && exit 1");
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args)
                                    .WithTimeout(TimeSpan.FromSeconds(5))
                                    .WithProcessId("test-build-456")
                                    .WithProcessTracker(_mockProcessTracker.Object)
                                    .WithLogging(true);

        var startTime = DateTime.UtcNow;

        var results = new List<ProcessOutputLine>();
        await foreach (var outputLine in command.ExecuteAsync(_cancellationTokenSource.Token))
        {
            results.Add(outputLine);
        }

        var duration = DateTime.UtcNow - startTime;

        duration.Should().BeLessThan(TimeSpan.FromSeconds(5), "Process should not hang and should complete quickly");

        results.Should().NotBeEmpty("Result should not be empty even when process fails");

        _mockProcessTracker.Verify(x => x.RegisterProcess(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        _mockProcessTracker.Verify(x => x.UnregisterProcess(It.IsAny<int>()), Times.Once);

        _mockUksfLogger.Verify(x => x.LogWarning(It.Is<string>(s => s.Contains("non-zero code"))), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_Should_DeliverTimeoutAsErrorOutput_NotThrowOperationCanceledException()
    {
        GetPlatformCommand(out var executable, out var args, SleepCommand(10));
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args).WithTimeout(TimeSpan.FromSeconds(3));

        var startTime = DateTime.UtcNow;

        var results = new List<ProcessOutputLine>();
        await foreach (var outputLine in command.ExecuteAsync(_cancellationTokenSource.Token))
        {
            results.Add(outputLine);
        }

        var duration = DateTime.UtcNow - startTime;
        duration.Should().BeLessThan(TimeSpan.FromSeconds(5), "Should timeout within reasonable time");

        var errorLines = results.Where(r => r.Type == ProcessOutputType.Error).ToList();
        errorLines.Should().NotBeEmpty("Timeout should produce an error output line");
        errorLines.Should().Contain(r => r.Exception is TimeoutException, "Timeout should produce a TimeoutException");
        errorLines.Should().Contain(r => r.Content.Contains("timed out"), "Timeout error should mention timing out");
    }

    [Fact]
    public async Task ExecuteAsync_Should_HandleTimeout_WithoutThrowingOperationCanceledException()
    {
        GetPlatformCommand(out var executable, out var args, SleepCommand(15));
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args).WithTimeout(TimeSpan.FromSeconds(3));

        var startTime = DateTime.UtcNow;

        var results = new List<ProcessOutputLine>();
        await foreach (var outputLine in command.ExecuteAsync(_cancellationTokenSource.Token))
        {
            results.Add(outputLine);
        }

        var duration = DateTime.UtcNow - startTime;
        duration.Should().BeLessThan(TimeSpan.FromSeconds(5), "Should timeout within reasonable time");

        results.Should().NotBeEmpty("Should contain timeout error output");
        results.Where(r => r.Type == ProcessOutputType.Error).Should().NotBeEmpty("Timeout should be reported as an error");
    }

    [Fact]
    public async Task ExecuteAsync_Should_NotProduceErrorOutputLines_When_CancelledDuringExecution()
    {
        var cancellationTokenSource = new CancellationTokenSource();
        GetPlatformCommand(out var executable, out var args, SleepCommand(5));
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args).WithTimeout(TimeSpan.FromSeconds(5));

        var results = new List<ProcessOutputLine>();
        var operationCancelledExceptionThrown = false;

        var collectTask = Task.Run(async () =>
            {
                try
                {
                    await foreach (var outputLine in command.ExecuteAsync(cancellationTokenSource.Token))
                    {
                        results.Add(outputLine);
                    }
                }
                catch (OperationCanceledException)
                {
                    operationCancelledExceptionThrown = true;
                }
            }
        );

        await Task.Delay(100);
        cancellationTokenSource.Cancel();

        await collectTask;

        operationCancelledExceptionThrown.Should().BeTrue("Cancellation should throw OperationCanceledException");

        var errorLines = results.Where(r => r.Type == ProcessOutputType.Error).ToList();
        var cancellationErrorLines = errorLines.Where(r => r.Exception is OperationCanceledException).ToList();

        cancellationErrorLines.Should().BeEmpty("Cancellation should not be treated as an error that would cause build failure");
    }

    [Fact]
    public async Task ExecuteAsync_Should_NotRegisterProcess_When_BuildIdIsNull()
    {
        GetPlatformCommand(out var executable, out var args, "echo test");
        var processService = new ProcessCommandFactory(_mockUksfLogger.Object);
        var command = processService.CreateCommand(executable, ".", args).WithTimeout(TimeSpan.FromSeconds(5));

        var results = new List<ProcessOutputLine>();
        await foreach (var outputLine in command.ExecuteAsync(_cancellationTokenSource.Token))
        {
            results.Add(outputLine);
        }

        results.Should().NotBeEmpty();
        _mockProcessTracker.Verify(x => x.RegisterProcess(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }
}
