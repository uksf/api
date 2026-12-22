using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public class CampaignsControllerMissingTests
{
    [Fact]
    public async Task Put_of_a_missing_campaign_is_not_found()
    {
        var campaigns = new Mock<ICampaignsContext>();
        campaigns.Setup(x => x.GetSingle("missing")).Returns((DomainCampaign)null);
        var controller = new CampaignsController(
            campaigns.Object,
            Mock.Of<IOperationsContext>(),
            Mock.Of<IIntelPagesContext>(),
            Mock.Of<IOperationsService>(),
            Mock.Of<IUksfLogger>()
        );

        var act = () => controller.Put(new DomainCampaign { Id = "missing", Name = "Gone" });

        await act.Should().ThrowAsync<NotFoundException>().WithMessage("*Campaign not found*");
        campaigns.Verify(x => x.Replace(It.IsAny<DomainCampaign>()), Times.Never);
    }
}
