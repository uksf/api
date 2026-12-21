using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using Xunit;

namespace UKSF.Api.Modpack.Tests;

public partial class BuildsServiceTests
{
    [Fact]
    public async Task When_creating_rc_build_with_previous_failed_build()
    {
        const string Version = "1.1.0";
        _mockBuildsContext.Setup(x => x.Get(It.IsAny<Func<DomainModpackBuild, bool>>()))
                          .Returns(
                              new List<DomainModpackBuild>
                              {
                                  new()
                                  {
                                      Version = Version,
                                      BuildNumber = 1,
                                      EnvironmentVariables = new Dictionary<string, object>
                                      {
                                          { "configuration", "release" },
                                          { "ace_updated", true },
                                          { "acre_updated", true },
                                          { "uksf_air_updated", true }
                                      },
                                      Steps =
                                      [
                                          new ModpackBuildStep("Build ACE") { Finished = true, BuildResult = ModpackBuildResult.Failed },

                                          new ModpackBuildStep("Build ACRE") { Finished = true, BuildResult = ModpackBuildResult.Cancelled },

                                          new ModpackBuildStep("Build Air") { Finished = false }
                                      ]
                                  }
                              }
                          );

        _mockAccountContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainAccount, bool>>())).Returns(new DomainAccount { Id = "accountId" });
        _mockBuildStepService.Setup(x => x.GetSteps(GameEnvironment.Rc)).Returns([]);

        GithubCommit githubCommit = new() { Author = "author" };
        var result = await _subject.CreateRcBuild(Version, githubCommit);

        result.Environment.Should().Be(GameEnvironment.Rc);
        result.BuildNumber.Should().Be(2);
        result.BuilderId.Should().Be("accountId");
        result.EnvironmentVariables.Should().Contain("ace_updated", true);
        result.EnvironmentVariables.Should().Contain("acre_updated", true);
        result.EnvironmentVariables.Should().Contain("uksf_air_updated", true);
    }

    [Fact]
    public async Task When_creating_rc_build_with_previous_successful_build()
    {
        const string Version = "1.1.0";
        _mockBuildsContext.Setup(x => x.Get(It.IsAny<Func<DomainModpackBuild, bool>>()))
                          .Returns(
                              new List<DomainModpackBuild>
                              {
                                  new()
                                  {
                                      Version = Version,
                                      BuildNumber = 1,
                                      EnvironmentVariables = new Dictionary<string, object>
                                      {
                                          { "configuration", "release" },
                                          { "ace_updated", true },
                                          { "acre_updated", true },
                                          { "uksf_air_updated", true }
                                      }
                                  }
                              }
                          );
        _mockAccountContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainAccount, bool>>())).Returns(new DomainAccount { Id = "accountId" });
        _mockBuildStepService.Setup(x => x.GetSteps(GameEnvironment.Rc)).Returns([]);

        GithubCommit githubCommit = new() { Author = "author" };
        var result = await _subject.CreateRcBuild(Version, githubCommit);

        result.Environment.Should().Be(GameEnvironment.Rc);
        result.BuildNumber.Should().Be(2);
        result.BuilderId.Should().Be("accountId");
        result.EnvironmentVariables.Should().NotContainKeys("ace_updated", "acre_updated", "uksf_air_updated");
    }
}
