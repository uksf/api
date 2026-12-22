using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using Xunit;

namespace UKSF.Api.Modpack.Tests;

public class BuildsServiceMetadataAndCancelTests
{
    private readonly Mock<IBuildsContext> _mockBuildsContext = new();
    private readonly Mock<IBuildStepService> _mockBuildStepService = new();
    private readonly BuildsService _subject;

    public BuildsServiceMetadataAndCancelTests()
    {
        _mockBuildStepService.Setup(x => x.GetSteps(It.IsAny<GameEnvironment>())).Returns([]);
        _subject = new BuildsService(
            _mockBuildsContext.Object,
            _mockBuildStepService.Object,
            new Mock<IAccountContext>().Object,
            new Mock<IHttpContextService>().Object,
            new Mock<IBuildProcessTracker>().Object,
            new Mock<IUksfLogger>().Object
        );
    }

    [Fact]
    public async Task CreateReleaseBuild_does_not_mutate_previous_rc_commit()
    {
        var previousCommit = new GithubCommit
        {
            Branch = "release",
            After = "abc123",
            Message = "Original RC message"
        };
        var previousBuild = new DomainModpackBuild
        {
            Version = "1.0.0",
            BuildNumber = 2,
            Environment = GameEnvironment.Rc,
            Commit = previousCommit
        };
        _mockBuildsContext.Setup(x => x.Get(It.IsAny<Func<DomainModpackBuild, bool>>())).Returns([previousBuild]);

        var releaseBuild = await _subject.CreateReleaseBuild("1.0.0");

        releaseBuild.Commit.Message.Should().Be("Release deployment (no content changes)");
        previousCommit.Message.Should().Be("Original RC message");
    }

    [Fact]
    public async Task CreateRebuild_clones_commit_and_environment_variables()
    {
        var previousEnv = new Dictionary<string, object> { { "configuration", "development" } };
        var previousCommit = new GithubCommit
        {
            Branch = "main",
            After = "old-sha",
            Message = "Original dev message"
        };
        var previousBuild = new DomainModpackBuild
        {
            Version = "1.0.0",
            BuildNumber = 3,
            Environment = GameEnvironment.Development,
            Commit = previousCommit,
            EnvironmentVariables = previousEnv
        };
        _mockBuildsContext.Setup(x => x.Get(It.IsAny<Func<DomainModpackBuild, bool>>())).Returns([previousBuild]);

        var rebuild = await _subject.CreateRebuild(previousBuild, "new-sha");

        rebuild.Commit.Should().NotBeSameAs(previousCommit);
        rebuild.EnvironmentVariables.Should().NotBeSameAs(previousEnv);
        previousCommit.After.Should().Be("old-sha");
        previousCommit.Message.Should().Be("Original dev message");
    }

    [Fact]
    public async Task CancelBuild_always_records_cancelled_even_when_step_has_warning()
    {
        var build = new DomainModpackBuild
        {
            Id = "b1",
            Running = true,
            Steps = [new ModpackBuildStep("Step 1") { BuildResult = ModpackBuildResult.Warning }]
        };

        _mockBuildsContext.Setup(x => x.TryFinish(build.Id, ModpackBuildResult.Cancelled, It.IsAny<DateTime>())).ReturnsAsync(true);

        await _subject.CancelBuild(build);

        build.BuildResult.Should().Be(ModpackBuildResult.Cancelled);
    }
}
