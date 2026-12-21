using System;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using UKSF.Api.AppStart;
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
        var services = new ServiceCollection();
        services.AddSingleton(builds.Object);
        services.AddSingleton(modpack.Object);
        await using var provider = services.BuildServiceProvider();

        var queue = provider.StartBuildQueue(TimeSpan.FromMilliseconds(50));

        modpack.Verify(x => x.RunQueuedBuilds(), Times.Never, "the queue started while a step-only interrupted build was still being cleaned up");
        cleanup.SetResult(1);
        await queue.WaitAsync(TimeSpan.FromSeconds(5));
        modpack.Verify(x => x.RunQueuedBuilds(), Times.Once);
    }
}
