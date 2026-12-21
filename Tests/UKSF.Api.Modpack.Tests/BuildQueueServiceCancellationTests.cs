using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Models;
using Xunit;

namespace UKSF.Api.Modpack.Tests;

public class BuildQueueServiceCancellationTests
{
    private readonly Mock<IBuildProcessorService> _mockBuildProcessorService = new();
    private readonly Mock<IUksfLogger> _mockLogger = new();
    private readonly BuildQueueService _subject;

    public BuildQueueServiceCancellationTests()
    {
        _subject = new BuildQueueService(_mockBuildProcessorService.Object, _mockLogger.Object, 30);
    }

    [Fact]
    public async Task Queued_build_that_is_cancelled_never_runs()
    {
        var blockingBuild = new DomainModpackBuild { Id = "blocking" };
        var cancelledBuild = new DomainModpackBuild { Id = "cancelled" };
        var nextBuild = new DomainModpackBuild { Id = "next" };
        var blockingStarted = new TaskCompletionSource();
        var releaseBlocking = new TaskCompletionSource();
        var nextProcessed = new TaskCompletionSource();

        _mockBuildProcessorService
            .Setup(x => x.ProcessBuildWithErrorHandling(It.Is<DomainModpackBuild>(b => b.Id == "blocking"), It.IsAny<CancellationTokenSource>()))
            .Returns(async () =>
                {
                    blockingStarted.SetResult();
                    await releaseBlocking.Task;
                }
            );
        _mockBuildProcessorService
            .Setup(x => x.ProcessBuildWithErrorHandling(It.Is<DomainModpackBuild>(b => b.Id == "next"), It.IsAny<CancellationTokenSource>()))
            .Returns(() =>
                {
                    nextProcessed.SetResult();
                    return Task.CompletedTask;
                }
            );
        _mockBuildProcessorService
            .Setup(x => x.ProcessBuildWithErrorHandling(It.Is<DomainModpackBuild>(b => b.Id == "cancelled"), It.IsAny<CancellationTokenSource>()))
            .Returns(Task.CompletedTask);

        _subject.QueueBuild(blockingBuild);
        await Task.WhenAny(blockingStarted.Task, Task.Delay(2000));
        blockingStarted.Task.IsCompleted.Should().BeTrue("blocking build should start");

        _subject.QueueBuild(cancelledBuild);
        _subject.QueueBuild(nextBuild);

        _subject.CancelQueued("cancelled").Should().BeTrue();
        releaseBlocking.SetResult();

        await Task.WhenAny(nextProcessed.Task, Task.Delay(2000));
        nextProcessed.Task.IsCompleted.Should().BeTrue("subsequent build should still run");
        _mockBuildProcessorService.Verify(
            x => x.ProcessBuildWithErrorHandling(It.Is<DomainModpackBuild>(b => b.Id == "cancelled"), It.IsAny<CancellationTokenSource>()),
            Times.Never
        );
    }

    [Fact]
    public async Task CancelAll_prevents_queued_builds_from_starting()
    {
        var blockingBuild = new DomainModpackBuild { Id = "blocking" };
        var queuedBuild = new DomainModpackBuild { Id = "queued" };
        var blockingStarted = new TaskCompletionSource();
        var releaseBlocking = new TaskCompletionSource();

        _mockBuildProcessorService
            .Setup(x => x.ProcessBuildWithErrorHandling(It.Is<DomainModpackBuild>(b => b.Id == "blocking"), It.IsAny<CancellationTokenSource>()))
            .Returns(async () =>
                {
                    blockingStarted.SetResult();
                    await releaseBlocking.Task;
                }
            );
        _mockBuildProcessorService
            .Setup(x => x.ProcessBuildWithErrorHandling(It.Is<DomainModpackBuild>(b => b.Id == "queued"), It.IsAny<CancellationTokenSource>()))
            .Returns(Task.CompletedTask);

        _subject.QueueBuild(blockingBuild);
        await Task.WhenAny(blockingStarted.Task, Task.Delay(2000));
        _subject.QueueBuild(queuedBuild);

        await _subject.CancelAll();
        releaseBlocking.SetResult();
        await Task.Delay(200);

        _mockBuildProcessorService.Verify(
            x => x.ProcessBuildWithErrorHandling(It.Is<DomainModpackBuild>(b => b.Id == "queued"), It.IsAny<CancellationTokenSource>()),
            Times.Never
        );
    }
}
