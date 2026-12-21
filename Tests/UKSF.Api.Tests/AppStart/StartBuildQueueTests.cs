using System;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using UKSF.Api.AppStart;
using UKSF.Api.Core;
using UKSF.Api.Modpack.Services;
using Xunit;

namespace UKSF.Api.Tests.AppStart;

public class StartBuildQueueTests
{
    [Fact]
    public async Task The_queue_does_not_start_until_interrupted_cleanup_finishes_even_past_its_deadline()
    {
        var cleanup = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var builds = new Mock<IBuildsService>();
        builds.Setup(x => x.CancelInterruptedBuilds()).Returns(cleanup.Task);
        var modpack = new Mock<IModpackService>();
        var logger = new Mock<IUksfLogger>();
        var services = new ServiceCollection();
        services.AddSingleton(builds.Object);
        services.AddSingleton(modpack.Object);
        services.AddSingleton(logger.Object);
        await using var provider = services.BuildServiceProvider();

        var queue = provider.StartBuildQueue(TimeSpan.FromMilliseconds(50));

        logger.Verify(x => x.LogInfo("build queue starts after interrupted build cleanup finishes"), Times.Once);
        modpack.Verify(x => x.RunQueuedBuilds(), Times.Never, "the queue started while a step-only interrupted build was still being cleaned up");
        cleanup.SetResult(1);
        await queue.WaitAsync(TimeSpan.FromSeconds(5));
        modpack.Verify(x => x.RunQueuedBuilds(), Times.Once);
    }

    [Fact]
    public async Task A_cleanup_fault_after_the_deadline_is_logged_and_the_queue_stays_unstarted()
    {
        var cleanup = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var builds = new Mock<IBuildsService>();
        builds.Setup(x => x.CancelInterruptedBuilds()).Returns(cleanup.Task);
        var modpack = new Mock<IModpackService>();
        var logger = new Mock<IUksfLogger>();
        var services = new ServiceCollection();
        services.AddSingleton(builds.Object);
        services.AddSingleton(modpack.Object);
        services.AddSingleton(logger.Object);
        await using var provider = services.BuildServiceProvider();

        var queue = provider.StartBuildQueue(TimeSpan.FromMilliseconds(50));

        modpack.Verify(x => x.RunQueuedBuilds(), Times.Never);
        cleanup.SetException(new InvalidOperationException("cleanup failed"));
        Exception observed = null;
        try
        {
            await queue.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception exception)
        {
            observed = exception;
        }

        logger.Verify(
            x => x.LogError(It.Is<string>(message => message.Contains("cleanup")), It.Is<Exception>(exception => exception.Message == "cleanup failed")),
            Times.Once,
            $"interrupted build cleanup fault was not logged (queue {queue.Status}: {observed?.Message ?? queue.Exception?.ToString()})"
        );
        modpack.Verify(x => x.RunQueuedBuilds(), Times.Never, "RunQueuedBuilds started after interrupted build cleanup failed");
    }
}
