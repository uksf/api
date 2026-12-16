using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Models;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class DisabledLaunchHttpTests : IAsyncLifetime
{
    private readonly Mock<IGameServersService> _servers = new();
    private readonly Mock<IGameServerLaunchService> _launch = new();
    private readonly Mock<ICampaignMissionsService> _missions = new();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        var campaign = new DomainCampaign { Id = "c1" };
        var operation = new DomainOperation
        {
            Id = "o1",
            CampaignId = "c1",
            Title = "Op"
        };
        var mission = new DomainMission
        {
            Id = "m1",
            OperationId = "o1",
            Title = "Mission",
            MissionName = "op.pbo",
            ServerId = "s1"
        };
        var campaigns = new Mock<ICampaignsContext>();
        var operations = new Mock<IOperationsContext>();
        var stored = new Mock<ICampaignMissionsContext>();
        campaigns.Setup(x => x.GetSingle("c1")).Returns(campaign);
        operations.Setup(x => x.GetSingle("o1")).Returns(operation);
        stored.Setup(x => x.GetSingle("m1")).Returns(mission);
        _servers.Setup(x => x.GetDisabledState()).Returns(true);
        _servers.Setup(x => x.GetServer("s1")).Returns(new DomainGameServer { Id = "s1", Name = "Main" });
        _host = await ApiHost.Start(services =>
            {
                ApiHost.Replace(services, _servers.Object);
                ApiHost.Replace(services, _launch.Object);
                ApiHost.Replace(services, _missions.Object);
                ApiHost.Replace(services, campaigns.Object);
                ApiHost.Replace(services, operations.Object);
                ApiHost.Replace(services, stored.Object);
                ApiHost.Replace(services, new Mock<IGameServerProcessManager>().Object);
                ApiHost.Replace(services, new Mock<IMissionsService>().Object);
                ApiHost.Replace(services, new Mock<IRptLogService>().Object);
                ApiHost.Replace(services, new Mock<IMissionFileAoService>().Object);
                ApiHost.Replace(services, new Mock<IMissionAoService>().Object);
            }
        );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Direct_and_campaign_launch_refuse_a_non_admin_while_control_is_disabled(bool campaign)
    {
        var client = _host.As(MongoDB.Bson.ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Servers);
        var response = campaign
            ? await client.PostAsync("/campaigns/c1/operations/o1/missions/m1/launch", null)
            : await client.PostAsJsonAsync("/gameservers/s1/launch", new { missionName = "op.pbo" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        _launch.Verify(x => x.LaunchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _missions.Verify(x => x.LaunchMissionAsync(It.IsAny<DomainMission>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task An_admin_can_still_launch_a_campaign_while_control_is_disabled()
    {
        _missions.Setup(x => x.LaunchMissionAsync(It.IsAny<DomainMission>(), It.IsAny<string>())).ReturnsAsync([]);
        var client = _host.As(MongoDB.Bson.ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Servers, Permissions.Admin);

        var response = await client.PostAsync("/campaigns/c1/operations/o1/missions/m1/launch", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _missions.Verify(x => x.LaunchMissionAsync(It.IsAny<DomainMission>(), It.IsAny<string>()), Times.Once);
    }
}
