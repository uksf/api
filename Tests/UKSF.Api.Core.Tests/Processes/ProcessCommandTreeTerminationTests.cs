using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.Core.Tests.Processes;

public class ProcessCommandTreeTerminationTests : IDisposable
{
    private static readonly TimeSpan ProcessTimeout = OperatingSystem.IsWindows() ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(3);
    private readonly List<int> _spawnedPids = [];

    public void Dispose()
    {
        foreach (var pid in _spawnedPids)
        {
            TryKill(pid);
        }
    }

    [Fact]
    public async Task Timeout_KillsProcessTree_AndUnregistersProcess()
    {
        var logger = new Mock<IUksfLogger>();
        var tracker = new Mock<IProcessTracker>();
        var parentPid = 0;
        tracker.Setup(x => x.RegisterProcess(It.IsAny<int>(), "build-timeout", It.IsAny<string>()))
               .Callback<int, string, string>((pid, _, _) =>
                   {
                       parentPid = pid;
                       _spawnedPids.Add(pid);
                   }
               );

        var (executable, arguments) = ParentChildSleepCommand();
        var command = new ProcessCommandFactory(logger.Object).CreateCommand(executable, ".", arguments)
                                                              .WithProcessId("build-timeout")
                                                              .WithProcessTracker(tracker.Object)
                                                              .WithTimeout(ProcessTimeout);

        var childPid = 0;
        var outputs = new List<UKSF.Api.Core.Processes.ProcessOutputLine>();
        await foreach (var line in command.ExecuteAsync(CancellationToken.None))
        {
            outputs.Add(line);
            if (TryParseChildPid(line.Content, out var parsed))
            {
                childPid = parsed;
                _spawnedPids.Add(childPid);
            }
        }

        parentPid.Should().BeGreaterThan(0);
        childPid.Should().BeGreaterThan(0);
        outputs.Should().Contain(line => line.Type == ProcessOutputType.Error && line.Exception is TimeoutException);
        WaitForExit(parentPid).Should().BeTrue($"parent process {parentPid} should exit after timeout");
        WaitForExit(childPid).Should().BeTrue($"child process {childPid} should exit after timeout");
        tracker.Verify(x => x.UnregisterProcess(parentPid), Times.Once);
    }

    [Fact]
    public async Task Cancel_KillsProcessTree_AndUnregistersProcess()
    {
        var logger = new Mock<IUksfLogger>();
        var tracker = new Mock<IProcessTracker>();
        var parentPid = 0;
        tracker.Setup(x => x.RegisterProcess(It.IsAny<int>(), "build-cancel", It.IsAny<string>()))
               .Callback<int, string, string>((pid, _, _) =>
                   {
                       parentPid = pid;
                       _spawnedPids.Add(pid);
                   }
               );

        var (executable, arguments) = ParentChildSleepCommand();
        var command = new ProcessCommandFactory(logger.Object).CreateCommand(executable, ".", arguments)
                                                              .WithProcessId("build-cancel")
                                                              .WithProcessTracker(tracker.Object)
                                                              .WithTimeout(TimeSpan.FromSeconds(30));

        using var cts = new CancellationTokenSource();
        var childPid = 0;
        var act = async () =>
        {
            await foreach (var line in command.ExecuteAsync(cts.Token))
            {
                if (TryParseChildPid(line.Content, out var parsed))
                {
                    childPid = parsed;
                    _spawnedPids.Add(childPid);
                    cts.Cancel();
                }
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
        parentPid.Should().BeGreaterThan(0);
        childPid.Should().BeGreaterThan(0);
        WaitForExit(parentPid).Should().BeTrue($"parent process {parentPid} should exit after cancel");
        WaitForExit(childPid).Should().BeTrue($"child process {childPid} should exit after cancel");
        tracker.Verify(x => x.UnregisterProcess(parentPid), Times.Once);
    }

    private static (string Executable, string Arguments) ParentChildSleepCommand()
    {
        if (OperatingSystem.IsWindows())
        {
            return ("powershell.exe",
                    "-NoProfile -NonInteractive -Command \"$c = Start-Process -FilePath cmd.exe -ArgumentList '/c','ping -n 61 127.0.0.1 >nul' -PassThru -WindowStyle Hidden; Write-Output ('CHILD:' + $c.Id); Start-Sleep 60\"");
        }

        return ("sh", "-c \"sleep 60 & echo CHILD:$!; wait\"");
    }

    private static bool TryParseChildPid(string line, out int pid)
    {
        pid = 0;
        if (string.IsNullOrEmpty(line) || !line.StartsWith("CHILD:", StringComparison.Ordinal))
        {
            return false;
        }

        return int.TryParse(line["CHILD:".Length..].Trim(), out pid);
    }

    private static bool WaitForExit(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.WaitForExit(2000);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static void TryKill(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch { }
    }
}
