using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Controllers;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using UKSF.Api.Modpack.Signalr.Clients;
using UKSF.Api.Modpack.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Modpack.Tests.Controllers;

public class ModpackControllerValidationTests
{
    private readonly Mock<IModpackService> _mockModpackService = new();
    private readonly Mock<IReleasesContext> _mockReleasesContext = new();
    private readonly ModpackController _controller;
    private readonly ModpackService _modpackService;
    private readonly ReleaseService _releaseService;

    public ModpackControllerValidationTests()
    {
        _controller = new ModpackController(_mockModpackService.Object, new Mock<IGithubService>().Object);
        _releaseService = new ReleaseService(
            _mockReleasesContext.Object,
            new Mock<IAccountContext>().Object,
            new Mock<IGithubService>().Object,
            new Mock<IWorkshopModsService>().Object,
            new Mock<IUksfLogger>().Object
        );
        _modpackService = new ModpackService(
            _mockReleasesContext.Object,
            new Mock<IBuildsContext>().Object,
            _releaseService,
            new Mock<IBuildsService>().Object,
            new Mock<IBuildQueueService>().Object,
            new Mock<IGithubService>().Object,
            new Mock<IVersionService>().Object,
            new Mock<IVariablesService>().Object,
            new Mock<IHubContext<ModpackHub, IModpackClient>>().Object,
            new Mock<IHttpContextService>().Object,
            new Mock<IGitService>().Object,
            new Mock<IWorkshopModsService>().Object,
            new Mock<IUksfLogger>().Object
        );
    }

    [Fact]
    public void GetBuildStep_throws_not_found_for_negative_index()
    {
        var build = new DomainModpackBuild { Id = "b1", Steps = [new ModpackBuildStep("Step 0")] };
        _mockModpackService.Setup(x => x.GetBuild("b1")).Returns(build);

        var act = () => _controller.GetBuildStep("b1", -1);

        act.Should().Throw<NotFoundException>();
    }

    [Fact]
    public async Task UpdateRelease_checks_stored_release_is_draft_not_request_body()
    {
        var published = new DomainModpackRelease
        {
            Id = "r1",
            Version = "1.0.0",
            IsDraft = false
        };
        var spoofedBody = new DomainModpackRelease
        {
            Id = "r1",
            Version = "1.0.0",
            IsDraft = true,
            Changelog = "hacked"
        };
        _mockModpackService.Setup(x => x.GetRelease("1.0.0")).Returns(published);

        var act = () => _controller.UpdateRelease("1.0.0", spoofedBody);

        await act.Should().ThrowAsync<BadRequestException>();
        _mockModpackService.Verify(x => x.UpdateReleaseDraft(It.IsAny<DomainModpackRelease>()), Times.Never);
    }

    [Fact]
    public async Task RegenerateReleaseDraftChangelog_throws_not_found_when_release_missing()
    {
        _mockReleasesContext.Setup(x => x.GetSingle(It.IsAny<System.Func<DomainModpackRelease, bool>>())).Returns((DomainModpackRelease)null);

        var act = () => _modpackService.RegenerateReleaseDraftChangelog("9.9.9");

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task RegenerateReleaseDraftChangelog_throws_bad_request_when_release_published()
    {
        var published = new DomainModpackRelease
        {
            Id = "r1",
            Version = "1.0.0",
            IsDraft = false
        };
        _mockReleasesContext.Setup(x => x.GetSingle(It.IsAny<System.Func<DomainModpackRelease, bool>>())).Returns(published);

        var act = () => _modpackService.RegenerateReleaseDraftChangelog("1.0.0");

        await act.Should().ThrowAsync<BadRequestException>();
    }

    [Fact]
    public async Task UpdateDraft_throws_bad_request_when_stored_release_is_not_draft()
    {
        var published = new DomainModpackRelease
        {
            Id = "r1",
            Version = "1.0.0",
            IsDraft = false
        };
        _mockReleasesContext.Setup(x => x.GetSingle("r1")).Returns(published);

        var act = () => _releaseService.UpdateDraft(
            new DomainModpackRelease
            {
                Id = "r1",
                Version = "1.0.0",
                IsDraft = true,
                Changelog = "x"
            }
        );

        await act.Should().ThrowAsync<BadRequestException>();
    }
}
