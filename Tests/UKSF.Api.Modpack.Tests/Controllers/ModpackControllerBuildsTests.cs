using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Modpack.Controllers;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using Xunit;

namespace UKSF.Api.Modpack.Tests.Controllers;

public class ModpackControllerBuildsTests
{
    private readonly Mock<IModpackService> _mockModpackService = new();
    private readonly ModpackController _subject;

    public ModpackControllerBuildsTests()
    {
        _subject = new ModpackController(_mockModpackService.Object, new Mock<IGithubService>().Object);
    }

    private static DomainModpackBuild Build(string id, GameEnvironment environment, params ModpackBuildResult[] stepResults)
    {
        return new DomainModpackBuild
        {
            Id = id,
            BuildNumber = 7,
            Version = "5.23.8",
            Environment = environment,
            BuilderId = "builder",
            BuildResult = ModpackBuildResult.Success,
            Commit = new GithubCommit
            {
                Message = "Fix things",
                Branch = "refs/heads/main",
                After = "abcdef123"
            },
            Finished = true,
            IsRebuild = true,
            StartTime = new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc),
            EndTime = new DateTime(2026, 12, 3, 9, 30, 0, DateTimeKind.Utc),
            EnvironmentVariables = new Dictionary<string, object> { ["key"] = "value" },
            Steps = stepResults.Select((result, index) => new ModpackBuildStep($"Step {index}")
                                   {
                                       Index = index,
                                       BuildResult = result,
                                       Logs = [new ModpackBuildStepLogItem { Text = "log line" }]
                                   }
                               )
                               .ToList()
        };
    }

    [Fact]
    public void Release_candidates_are_summaries_without_steps()
    {
        _mockModpackService.Setup(x => x.GetRcBuilds()).Returns([Build("rc1", GameEnvironment.Rc, ModpackBuildResult.Success, ModpackBuildResult.Warning)]);

        var summary = _subject.GetReleaseCandidates().Should().ContainSingle().Subject;

        summary.Should()
               .BeEquivalentTo(
                   new ModpackBuildSummary(
                       "rc1",
                       "5.23.8",
                       7,
                       GameEnvironment.Rc,
                       ModpackBuildResult.Success,
                       true,
                       false,
                       true,
                       new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc),
                       new DateTime(2026, 12, 3, 9, 30, 0, DateTimeKind.Utc),
                       "builder",
                       new GithubCommit
                       {
                           Message = "Fix things",
                           Branch = "refs/heads/main",
                           After = "abcdef123"
                       },
                       true,
                       true
                   )
               );
        typeof(ModpackBuildSummary).GetProperty("Steps").Should().BeNull();
    }

    [Fact]
    public void Dev_builds_are_summaries_and_report_no_warning_or_steps_when_there_are_none()
    {
        _mockModpackService.Setup(x => x.GetDevBuilds()).Returns([Build("dev1", GameEnvironment.Development)]);

        var summary = _subject.GetBuilds().Should().ContainSingle().Subject;

        summary.Id.Should().Be("dev1");
        summary.HasSteps.Should().BeFalse();
        summary.HasWarning.Should().BeFalse();
    }

    [Fact]
    public void A_single_build_keeps_its_steps_and_logs()
    {
        _mockModpackService.Setup(x => x.GetBuild("rc1")).Returns(Build("rc1", GameEnvironment.Rc, ModpackBuildResult.Success));

        var build = _subject.GetBuild("rc1");

        build.Steps.Should().ContainSingle().Which.Logs.Should().ContainSingle().Which.Text.Should().Be("log line");
    }

    [Fact]
    public void A_missing_build_is_not_found()
    {
        var act = () => _subject.GetBuild("missing");

        act.Should().Throw<NotFoundException>();
    }
}
