using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Models;
using Xunit;

namespace UKSF.Api.Modpack.Tests;

public class BuildQueueServiceTests
{
    private const int CleanupDelaySeconds = 1;
    private readonly BuildQueueService _buildQueueService;
    private readonly Mock<IBuildProcessorService> _mockBuildProcessorService = new();
    private readonly Mock<IUksfLogger> _mockLogger = new();

    public BuildQueueServiceTests()
    {
        _buildQueueService = new BuildQueueService(_mockBuildProcessorService.Object, _mockLogger.Object, CleanupDelaySeconds);
    }

    [Fact]
    public async Task WhenCancellingAllBuilds_ShouldClearQueueAndCancelRunning()
    {
        var build1 = new DomainModpackBuild { Id = "testId1" };
        var build2 = new DomainModpackBuild { Id = "testId2" };
        var build3 = new DomainModpackBuild { Id = "testId3" };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _mockBuildProcessorService.Setup(x => x.ProcessBuildWithErrorHandling(It.IsAny<DomainModpackBuild>(), It.IsAny<CancellationTokenSource>()))
                                  .Returns((DomainModpackBuild b, CancellationTokenSource cts) =>
                                      {
                                          if (b.Id == "testId1")
                                          {
                                              started.TrySetResult();
                                              cts.Token.Register(() => cancelled.TrySetResult());
                                          }

                                          return Task.Delay(10000, cts.Token).ContinueWith(_ => { }, cts.Token);
                                      }
                                  );

        _buildQueueService.QueueBuild(build1);
        _buildQueueService.QueueBuild(build2);
        _buildQueueService.QueueBuild(build3);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await _buildQueueService.CancelAll();

        _buildQueueService.CancelQueued("testId2").Should().BeFalse("the queue should be cleared");
        _buildQueueService.CancelQueued("testId3").Should().BeFalse("the queue should be cleared");
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void WhenCancellingNonExistentQueuedBuild_ShouldReturnFalse()
    {
        var result = _buildQueueService.CancelQueued("nonExistentId");

        result.Should().BeFalse("the build doesn't exist in the queue");
    }

    [Fact]
    public async Task WhenCancellingQueuedBuild_ShouldRemoveFromQueue()
    {
        var build = new DomainModpackBuild { Id = "testId" };
        var blockingBuild = new DomainModpackBuild { Id = "blockingBuild" };
        var blockingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _mockBuildProcessorService.Setup(x => x.ProcessBuildWithErrorHandling(It.IsAny<DomainModpackBuild>(), It.IsAny<CancellationTokenSource>()))
                                  .Returns(Task.Delay(5000));
        _mockBuildProcessorService.Setup(x => x.ProcessBuildWithErrorHandling(
                                             It.Is<DomainModpackBuild>(b => b.Id == "blockingBuild"),
                                             It.IsAny<CancellationTokenSource>()
                                         )
                                  )
                                  .Returns(() =>
                                      {
                                          blockingStarted.TrySetResult();
                                          return blockingTcs.Task;
                                      }
                                  );

        _buildQueueService.QueueBuild(blockingBuild);
        await blockingStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _buildQueueService.QueueBuild(build);
        var result = _buildQueueService.CancelQueued("testId");
        blockingTcs.SetResult();

        result.Should().BeTrue("the build should be found and cancelled");
    }

    [Fact]
    public async Task WhenCancellingRunningBuild_ShouldCancelTokenSource()
    {
        var build = new DomainModpackBuild { Id = "testId" };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _mockBuildProcessorService.Setup(x => x.ProcessBuildWithErrorHandling(It.IsAny<DomainModpackBuild>(), It.IsAny<CancellationTokenSource>()))
                                  .Returns((DomainModpackBuild _, CancellationTokenSource cts) =>
                                      {
                                          started.TrySetResult();
                                          cts.Token.Register(() => cancelled.TrySetResult());
                                          return Task.Delay(10000, cts.Token).ContinueWith(_ => { }, cts.Token);
                                      }
                                  );

        _buildQueueService.QueueBuild(build);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _buildQueueService.CancelRunning("testId");

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task WhenCancellingRunningBuild_ShouldCleanupAfterCompletion()
    {
        var build = new DomainModpackBuild { Id = "testId" };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completionSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _mockBuildProcessorService.Setup(x => x.ProcessBuildWithErrorHandling(It.IsAny<DomainModpackBuild>(), It.IsAny<CancellationTokenSource>()))
                                  .Returns((DomainModpackBuild _, CancellationTokenSource cts) =>
                                      {
                                          started.TrySetResult();
                                          cts.Token.Register(() =>
                                              {
                                                  cancelled.TrySetResult();
                                                  completionSource.TrySetResult();
                                              }
                                          );
                                          return completionSource.Task;
                                      }
                                  );

        _buildQueueService.QueueBuild(build);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _buildQueueService.CancelRunning("testId");
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await Task.Delay(TimeSpan.FromSeconds(CleanupDelaySeconds).Add(TimeSpan.FromMilliseconds(200)));

        var newBuild = new DomainModpackBuild { Id = "testId2" };
        var newProcessed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mockBuildProcessorService
            .Setup(x => x.ProcessBuildWithErrorHandling(It.Is<DomainModpackBuild>(b => b.Id == "testId2"), It.IsAny<CancellationTokenSource>()))
            .Callback(() => newProcessed.TrySetResult())
            .Returns(Task.CompletedTask);

        _buildQueueService.QueueBuild(newBuild);

        await newProcessed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task WhenCancellingRunningBuildThatDoesNotComplete_ShouldLogWarning()
    {
        var build = new DomainModpackBuild { Id = "testId" };
        _mockLogger.Invocations.Clear();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var warningLogged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var neverCompletingTcs = new TaskCompletionSource();
        _mockBuildProcessorService.Setup(x => x.ProcessBuildWithErrorHandling(It.IsAny<DomainModpackBuild>(), It.IsAny<CancellationTokenSource>()))
                                  .Returns(() =>
                                      {
                                          started.TrySetResult();
                                          return neverCompletingTcs.Task;
                                      }
                                  );
        _mockLogger.Setup(x => x.LogWarning(It.Is<string>(s => s.Contains("testId") && s.Contains("cancelled") && s.Contains("not completed"))))
                   .Callback(() => warningLogged.TrySetResult());

        _buildQueueService.QueueBuild(build);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _buildQueueService.CancelRunning("testId");

        await warningLogged.Task.WaitAsync(TimeSpan.FromSeconds(CleanupDelaySeconds + 5));
        _mockLogger.Verify(x => x.LogWarning(It.Is<string>(s => s.Contains("testId") && s.Contains("cancelled") && s.Contains("not completed"))), Times.Once);
    }

    [Fact]
    public async Task WhenQueueingBuild_ShouldProcessQueue()
    {
        var build = new DomainModpackBuild { Id = "testId" };
        var processed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mockBuildProcessorService.Setup(x => x.ProcessBuildWithErrorHandling(It.IsAny<DomainModpackBuild>(), It.IsAny<CancellationTokenSource>()))
                                  .Callback(() => processed.TrySetResult())
                                  .Returns(Task.CompletedTask);

        _buildQueueService.QueueBuild(build);

        await processed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _mockBuildProcessorService.Verify(
            x => x.ProcessBuildWithErrorHandling(It.Is<DomainModpackBuild>(b => b.Id == "testId"), It.IsAny<CancellationTokenSource>()),
            Times.Once
        );
    }

    [Fact]
    public async Task WhenQueueingMultipleBuilds_ShouldProcessAllInQueue()
    {
        var processCount = 0;
        var allProcessed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _mockBuildProcessorService.Setup(x => x.ProcessBuildWithErrorHandling(It.IsAny<DomainModpackBuild>(), It.IsAny<CancellationTokenSource>()))
                                  .Callback(() =>
                                      {
                                          if (Interlocked.Increment(ref processCount) == 3)
                                          {
                                              allProcessed.TrySetResult();
                                          }
                                      }
                                  )
                                  .Returns(Task.CompletedTask);

        _buildQueueService.QueueBuild(new DomainModpackBuild { Id = "testId1" });
        _buildQueueService.QueueBuild(new DomainModpackBuild { Id = "testId2" });
        _buildQueueService.QueueBuild(new DomainModpackBuild { Id = "testId3" });

        await allProcessed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _mockBuildProcessorService.Verify(
            x => x.ProcessBuildWithErrorHandling(It.IsAny<DomainModpackBuild>(), It.IsAny<CancellationTokenSource>()),
            Times.Exactly(3)
        );
    }
}
