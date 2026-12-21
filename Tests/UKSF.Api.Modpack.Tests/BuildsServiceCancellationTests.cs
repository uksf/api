using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using Xunit;

namespace UKSF.Api.Modpack.Tests;

public class BuildsServiceCancellationTests
{
    private readonly Mock<IBuildsContext> _builds = new();
    private readonly Mock<IBuildProcessTracker> _processes = new();
    private readonly BuildsService _subject;

    public BuildsServiceCancellationTests()
    {
        _subject = new BuildsService(
            _builds.Object,
            new Mock<IBuildStepService>().Object,
            new Mock<IAccountContext>().Object,
            new Mock<IHttpContextService>().Object,
            _processes.Object,
            new Mock<IUksfLogger>().Object
        );
        _builds.Setup(x => x.Update(It.IsAny<DomainModpackBuild>(), It.IsAny<UpdateDefinition<DomainModpackBuild>>())).Returns(Task.CompletedTask);
        _builds.Setup(x => x.TryFinish(It.IsAny<string>(), It.IsAny<ModpackBuildResult>(), It.IsAny<DateTime>())).ReturnsAsync(true);
    }

    [Fact]
    public async Task CancelInterruptedBuilds_Should_ReturnCountOfCancelledBuilds()
    {
        var runningBuilds = new List<DomainModpackBuild>
        {
            new()
            {
                Id = "build1",
                Running = true,
                Steps = [new ModpackBuildStep("Step 1") { Running = true }]
            },
            new()
            {
                Id = "build2",
                Running = true,
                Steps = [new ModpackBuildStep("Step 2") { Running = true }]
            }
        };
        CommitStepUpdates(runningBuilds);

        var result = await _subject.CancelInterruptedBuilds();

        result.Should().Be(2);
        foreach (var build in runningBuilds)
        {
            build.Running.Should().BeFalse();
            build.Finished.Should().BeTrue();
            build.BuildResult.Should().Be(ModpackBuildResult.Cancelled);
            var runningStep = build.Steps.First();
            runningStep.Running.Should().BeFalse();
            runningStep.Finished.Should().BeTrue();
            runningStep.BuildResult.Should().Be(ModpackBuildResult.Cancelled);
        }
    }

    [Fact]
    public async Task CancelInterruptedBuilds_Should_ReturnZero_WhenNoRunningBuilds()
    {
        _builds.Setup(x => x.Get(It.IsAny<Func<DomainModpackBuild, bool>>())).Returns(new List<DomainModpackBuild>());

        var result = await _subject.CancelInterruptedBuilds();

        result.Should().Be(0);
    }

    [Fact]
    public async Task CancelInterruptedBuilds_DoesNotFinish_WhenTheStepUpdateDoesNotCommit()
    {
        var build = new DomainModpackBuild
        {
            Id = "build1",
            Running = true,
            Steps = [new ModpackBuildStep("Step 1") { Running = true }]
        };
        _builds.Setup(x => x.Get(It.IsAny<Func<DomainModpackBuild, bool>>())).Returns(new List<DomainModpackBuild> { build });
        _builds.Setup(x => x.GetSingle(build.Id)).Returns(build);
        _builds.Setup(x => x.Update(It.IsAny<DomainModpackBuild>(), It.IsAny<ModpackBuildStep>())).ReturnsAsync(false);

        var result = await _subject.CancelInterruptedBuilds();

        result.Should().Be(0, "a stale step update must not be counted as cancelled");
        build.Finished.Should().BeFalse("cleanup must not finish a build whose step update did not commit");
        build.Running.Should().BeTrue();
    }

    [Fact]
    public async Task EmergencyCleanupStuckBuilds_Should_MarkBuildsAsCancelled()
    {
        TrackProcesses("running-build", 2);
        var runningBuild = new DomainModpackBuild
        {
            Id = "running-build",
            Running = true,
            Steps = [new ModpackBuildStep("Test Step") { Running = true }]
        };
        CommitStepUpdates([runningBuild]);

        var result = await _subject.EmergencyCleanupStuckBuilds(_ => false);

        result.ProcessesKilled.Should().Be(2);
        result.BuildsCancelled.Should().Be(1);
        runningBuild.Running.Should().BeFalse();
        runningBuild.Finished.Should().BeTrue();
        runningBuild.BuildResult.Should().Be(ModpackBuildResult.Cancelled);
        runningBuild.Steps.First().Running.Should().BeFalse();
        runningBuild.Steps.First().Finished.Should().BeTrue();
        runningBuild.Steps.First().BuildResult.Should().Be(ModpackBuildResult.Cancelled);
    }

    [Fact]
    public async Task EmergencyCleanupStuckBuilds_Should_ReturnZero_WhenNoRunningBuilds()
    {
        _processes.Setup(x => x.GetTrackedProcesses()).Returns([]);
        _builds.Setup(x => x.Get(It.IsAny<Func<DomainModpackBuild, bool>>())).Returns(new List<DomainModpackBuild>());

        var result = await _subject.EmergencyCleanupStuckBuilds(_ => false);

        result.ProcessesKilled.Should().Be(0);
        result.BuildsCancelled.Should().Be(0);
        _processes.Verify(x => x.KillTrackedProcesses(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task EmergencyCleanupStuckBuilds_Should_UseProcessTracker_ToKillStuckProcesses()
    {
        TrackProcesses("running-build", 3);
        var runningBuild = new DomainModpackBuild
        {
            Id = "running-build",
            Running = true,
            Steps = [new ModpackBuildStep("Test Step") { Running = true }]
        };
        CommitStepUpdates([runningBuild]);

        var result = await _subject.EmergencyCleanupStuckBuilds(_ => false);

        result.ProcessesKilled.Should().Be(3);
        result.BuildsCancelled.Should().Be(1);
        _processes.Verify(x => x.KillTrackedProcesses("running-build"), Times.Once);
        _processes.Verify(x => x.KillTrackedProcesses(null), Times.Never);
    }

    private void TrackProcesses(string buildId, int count)
    {
        _processes.Setup(x => x.GetTrackedProcesses())
                  .Returns(Enumerable.Range(1, count).Select(id => new TrackedProcess(id, buildId, "child", DateTime.UtcNow)).ToList());
        _processes.Setup(x => x.KillTrackedProcesses(buildId)).Returns(count);
    }

    private void CommitStepUpdates(IReadOnlyList<DomainModpackBuild> builds)
    {
        _builds.Setup(x => x.Get(It.IsAny<Func<DomainModpackBuild, bool>>())).Returns(builds.ToList());
        _builds.Setup(x => x.GetSingle(It.IsAny<string>())).Returns<string>(id => builds.First(build => build.Id == id));
        _builds.Setup(x => x.Update(It.IsAny<DomainModpackBuild>(), It.IsAny<ModpackBuildStep>()))
               .Callback<DomainModpackBuild, ModpackBuildStep>((build, step) => build.Steps[step.Index] = step)
               .ReturnsAsync(true);
    }
}
