using System;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using UKSF.Api.Modpack.Signalr.Clients;
using UKSF.Api.Modpack.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Modpack.Tests.Services;

public sealed class BuildCancelOutcomeTests : IDisposable
{
    private readonly BuildRunnerFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_second_cancel_during_a_rejected_queued_finish_does_not_audit_success()
    {
        var build = await _fixture.Seed("Main");
        var finish = new TaskCompletionSource<BuildFinishOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var builds = new Mock<IBuildsService>();
        builds.Setup(x => x.CancelBuild(build)).Returns(finish.Task);
        var queue = new Mock<IBuildQueueService>();
        queue.SetupSequence(x => x.CancelQueued(build.Id)).Returns(true).Returns(false);
        var modpack = _fixture.Modpack(queue.Object, builds.Object);

        var first = modpack.CancelBuild(build);
        await modpack.CancelBuild(build);
        finish.SetResult(BuildFinishOutcome.Closed);
        var act = () => first;

        (await act.Should().ThrowAsync<UksfException>()).Which.StatusCode.Should().Be(409);
        _fixture.Logger.Verify(x => x.LogAudit(It.Is<string>(m => m.EndsWith(" cancelled")), It.IsAny<string>()), Times.Never);
        _fixture.Logger.Verify(
            x => x.LogAudit(It.Is<string>(m => m.Contains("was not cancelled because it is neither queued nor running")), It.IsAny<string>()),
            Times.Once
        );
    }

    [Fact]
    public async Task Cancelling_a_live_runner_audits_the_signal()
    {
        var build = await _fixture.Seed("Main");
        var queue = new Mock<IBuildQueueService>();
        queue.Setup(x => x.CancelLiveRunner(build.Id)).Returns(true);

        await _fixture.Modpack(queue.Object).CancelBuild(build);

        _fixture.Logger.Verify(x => x.LogAudit(It.Is<string>(m => m.EndsWith(" cancellation sent to its runner")), It.IsAny<string>()), Times.Once);
        _fixture.Logger.Verify(x => x.LogAudit(It.Is<string>(m => m.EndsWith(" cancelled")), It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData("before-dequeue")]
    [InlineData("after-dequeue")]
    public async Task Cancelling_through_the_service_on_either_side_of_dequeue_stores_cancelled_and_releases_tracking(string side)
    {
        var build = await _fixture.Seed("Main");
        var next = await _fixture.Seed("Next");
        var step = ScriptedStep.UntilCancelled("Main");
        var nextStep = new ScriptedStep("Next", _ => Task.CompletedTask);
        _fixture.Resolve(step, nextStep);
        BuildQueueService queue = null;
        Task cancel = null;
        if (side == "before-dequeue")
        {
            _fixture.Logger.Setup(x => x.LogInfo($"Handing off queued build {build.Id}")).Callback(() => cancel = _fixture.Modpack(queue).CancelBuild(build));
        }

        queue = new BuildQueueService(_fixture.Processor(), _fixture.Logger.Object);
        queue.QueueBuild(build);
        if (side == "after-dequeue")
        {
            await step.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancel = _fixture.Modpack(queue).CancelBuild(build);
        }

        queue.QueueBuild(next);
        await nextStep.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cancel;

        (await _fixture.WaitFinished(build.Id)).BuildResult.Should().Be(ModpackBuildResult.Cancelled);
        queue.CancelLiveRunner(build.Id).Should().BeFalse($"{build.Id} runner exited but is still tracked");
    }

    [Fact]
    public async Task Workshop_queues_a_replacement_after_signalling_a_live_runner()
    {
        var running = await _fixture.Seed("Main");
        running.Running = true;
        var queue = new Mock<IBuildQueueService>();
        queue.Setup(x => x.CancelLiveRunner(running.Id)).Returns(true);
        var builds = new Mock<IBuildsService>();
        builds.Setup(x => x.GetDevBuilds()).Returns([running]);
        var replacement = new DomainModpackBuild { Id = "replacement" };
        builds.Setup(x => x.CreateDevBuild("5.0.0", It.IsAny<GithubCommit>(), It.IsAny<NewBuild>())).ReturnsAsync(replacement);
        var github = new Mock<IGithubService>();
        github.Setup(x => x.GetLatestReferenceCommit("main")).ReturnsAsync(new GithubCommit());
        github.Setup(x => x.GetReferenceVersion("main")).ReturnsAsync("5.0.0");
        var modpack = new ModpackService(
            new Mock<IReleasesContext>().Object,
            _fixture.Context,
            new Mock<IReleaseService>().Object,
            builds.Object,
            queue.Object,
            github.Object,
            new Mock<IVersionService>().Object,
            new Mock<IVariablesService>().Object,
            new Mock<IHubContext<ModpackHub, IModpackClient>>().Object,
            new Mock<IHttpContextService>().Object,
            new Mock<IGitService>().Object,
            new Mock<IWorkshopModsService>().Object,
            _fixture.Logger.Object
        );
        var workshop = new WorkshopModsProcessingService(
            new Mock<IWorkshopModsContext>().Object,
            new Mock<IVariablesService>().Object,
            new Mock<ISteamCmdService>().Object,
            modpack,
            new Mock<IFileSystemService>().Object,
            _fixture.Logger.Object
        );

        await workshop.QueueDevBuild("Mod", WorkshopModStatus.Installed);

        queue.Verify(x => x.CancelLiveRunner(running.Id), Times.Once);
        queue.Verify(x => x.QueueBuild(replacement), Times.Once);
    }
}
