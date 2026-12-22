using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.BuildProcess.Steps;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using Xunit;

namespace UKSF.Api.Modpack.Tests;

public class BuildProcessorCommitTests
{
    [Fact]
    public async Task A_rejected_step_commit_is_not_a_successful_build()
    {
        var builds = new Mock<IBuildsService>();
        var logger = new Mock<IUksfLogger>();
        var steps = new Mock<IBuildStepService>();
        var build = new DomainModpackBuild
        {
            Id = "build-1",
            Environment = GameEnvironment.Development,
            Steps = [new ModpackBuildStep("Test Step")]
        };
        builds.Setup(x => x.UpdateBuildStep(build, It.IsAny<ModpackBuildStep>())).ReturnsAsync(false);
        steps.Setup(x => x.ResolveBuildStep("Test Step")).Returns(new CallbackStep());
        var subject = new BuildProcessorService(new Mock<IServiceProvider>().Object, steps.Object, builds.Object, logger.Object);

        await subject.ProcessBuildWithErrorHandling(build, new CancellationTokenSource());

        builds.Verify(x => x.SucceedBuild(build), Times.Never, "UpdateBuildStep returned false and the runner still finished the build as success");
        logger.Verify(
            x => x.LogError(It.Is<string>(message => message.Contains("did not commit") && message.Contains("Test Step"))),
            Times.AtLeastOnce,
            "a rejected step commit must name the step instead of succeeding silently"
        );
    }

    private sealed class CallbackStep : IBuildStep
    {
        private Func<Task> _updated = () => Task.CompletedTask;

        public void Init(
            IServiceProvider serviceProvider,
            IUksfLogger logger,
            DomainModpackBuild modpackBuild,
            ModpackBuildStep modpackBuildStep,
            Func<UpdateDefinition<DomainModpackBuild>, Task> buildUpdatedCallback,
            Func<Task> stepUpdatedCallback,
            CancellationTokenSource cancellationTokenSource
        )
        {
            _updated = stepUpdatedCallback;
        }

        public Task Start() => _updated();

        public bool CheckGuards() => true;

        public Task Setup() => Task.CompletedTask;

        public Task Process() => Task.CompletedTask;

        public Task Succeed() => _updated();

        public Task Fail(Exception exception) => Task.CompletedTask;

        public Task Cancel() => Task.CompletedTask;

        public void Warning(string message) { }

        public Task Skip() => Task.CompletedTask;
    }
}
