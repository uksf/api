using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.Core.Tests.Processes;

public class ProcessCommandTrackerCleanupTests
{
    [Fact]
    public async Task ExecuteAsync_unregisters_process_and_yields_ProcessCancelled_when_cancelled()
    {
        var mockTracker = new Mock<IProcessTracker>();
        var registered = new TaskCompletionSource<int>();
        mockTracker.Setup(x => x.RegisterProcess(It.IsAny<int>(), "build-1", It.IsAny<string>()))
                   .Callback<int, string, string>((pid, _, _) => registered.TrySetResult(pid));

        var (executable, arguments) = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ("cmd.exe", "/c ping -n 15 127.0.0.1 > nul") : ("sleep", "15");

        var command = new ProcessCommand(new Mock<IUksfLogger>().Object, executable, Path.GetTempPath(), arguments).WithProcessId("build-1")
            .WithProcessTracker(mockTracker.Object)
            .WithTimeout(TimeSpan.FromSeconds(30));

        using var cts = new CancellationTokenSource();
        var lines = new List<ProcessOutputLine>();

        var consumeTask = Task.Run(async () =>
            {
                await foreach (var line in command.ExecuteAsync(cts.Token))
                {
                    lines.Add(line);
                }
            }
        );

        var pid = await registered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cts.CancelAsync();
        var consume = async () => await consumeTask.WaitAsync(TimeSpan.FromSeconds(10));

        await consume.Should().ThrowAsync<OperationCanceledException>();
        lines.Should().NotContain(x => x.Type == ProcessOutputType.Error);
        mockTracker.Verify(x => x.UnregisterProcess(pid), Times.Once);
    }
}
