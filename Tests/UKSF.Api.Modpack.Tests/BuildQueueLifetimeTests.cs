using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Models;
using Xunit;

namespace UKSF.Api.Modpack.Tests;

public class BuildQueueLifetimeTests
{
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly Mock<IBuildProcessorService> _processor = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _sources = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _started = new();

    private BuildQueueService Queue(Func<string, Task> run)
    {
        _processor.Setup(x => x.ProcessBuildWithErrorHandling(It.IsAny<DomainModpackBuild>(), It.IsAny<CancellationTokenSource>()))
                  .Returns<DomainModpackBuild, CancellationTokenSource>((build, source) =>
                      {
                          _sources[build.Id] = source;
                          Started(build.Id).TrySetResult();
                          return run(build.Id);
                      }
                  );
        return new BuildQueueService(_processor.Object, _logger.Object);
    }

    private TaskCompletionSource Started(string id) => _started.GetOrAdd(id, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

    private static DomainModpackBuild Build(string id) => new() { Id = id };

    [Fact]
    public async Task A_runner_still_unwinding_after_cancel_all_stays_identifiable_until_it_exits()
    {
        var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = Queue(id => id == "first" ? exit.Task : Task.CompletedTask);
        queue.QueueBuild(Build("first"));
        await Started("first").Task.WaitAsync(TimeSpan.FromSeconds(5));

        await queue.CancelAll();

        _sources["first"].IsCancellationRequested.Should().BeTrue();
        queue.CancelLiveRunner("first").Should().BeTrue("first is still unwinding after CancelAll");

        exit.SetResult();
        queue.QueueBuild(Build("second"));
        await Started("second").Task.WaitAsync(TimeSpan.FromSeconds(5));
        queue.CancelLiveRunner("first").Should().BeFalse("first has exited");
        var token = () => _sources["first"].Token;
        token.Should().Throw<ObjectDisposedException>("the source of an exited runner is disposed");
    }

    [Fact]
    public async Task A_normal_completion_releases_its_tracking_and_source()
    {
        var queue = Queue(_ => Task.CompletedTask);
        queue.QueueBuild(Build("first"));
        queue.QueueBuild(Build("second"));
        await Started("second").Task.WaitAsync(TimeSpan.FromSeconds(5));

        queue.CancelLiveRunner("first").Should().BeFalse();
        var token = () => _sources["first"].Token;
        token.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public async Task A_skipped_entry_is_released_and_the_next_entry_runs()
    {
        BuildQueueService queue = null;
        _logger.Setup(x => x.LogInfo("Handing off queued build first")).Callback(() => queue.CancelQueued("first").Should().BeTrue());
        queue = Queue(_ => Task.CompletedTask);
        queue.QueueBuild(Build("first"));
        queue.QueueBuild(Build("second"));
        await Started("second").Task.WaitAsync(TimeSpan.FromSeconds(5));

        _sources.ContainsKey("first").Should().BeFalse("first was cancelled before handoff");
        queue.CancelLiveRunner("first").Should().BeFalse();
    }

    [Fact]
    public async Task A_cancel_during_handoff_does_not_report_a_runner_for_an_entry_that_is_skipped()
    {
        BuildQueueService queue = null;
        bool? signalled = null;
        _logger.Setup(x => x.LogInfo("Handing off queued build first"))
               .Callback(() =>
                   {
                       queue.CancelQueued("first").Should().BeTrue("the queued entry is still waiting at the handoff log");
                       signalled = queue.CancelLiveRunner("first");
                   }
               );
        queue = Queue(_ => Task.CompletedTask);
        queue.QueueBuild(Build("first"));
        queue.QueueBuild(Build("second"));
        await Started("second").Task.WaitAsync(TimeSpan.FromSeconds(5));

        signalled.Should().BeFalse("cancel during handoff of first reported a runner the queue then skipped");
        _sources.ContainsKey("first").Should().BeFalse("first was skipped after the handoff cancel");
    }

    [Theory]
    [InlineData("faulted")]
    [InlineData("thrown")]
    public async Task A_runner_fault_is_contained_and_the_next_entry_runs(string fault)
    {
        var queue = Queue(id => id != "first"    ? Task.CompletedTask :
                              fault == "faulted" ? Task.FromException(new InvalidOperationException("runner faulted")) :
                                                   throw new InvalidOperationException("runner threw")
        );
        queue.QueueBuild(Build("first"));
        queue.QueueBuild(Build("second"));

        await Started("second").Task.WaitAsync(TimeSpan.FromSeconds(5));

        queue.CancelLiveRunner("first").Should().BeFalse();
        _logger.Verify(x => x.LogError(It.Is<string>(m => m.Contains("first")), It.Is<Exception>(e => e.Message.StartsWith("runner"))), Times.Once);
    }
}
