using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Integrations.Teamspeak.Query;
using UKSF.Api.Integrations.Teamspeak.Services;
using UKSF.Api.Integrations.Teamspeak.Signalr.Clients;
using UKSF.Api.Integrations.Teamspeak.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Integrations.Teamspeak.Tests.Services;

public class TeamspeakServiceMessageNullTests
{
    [Fact]
    public async Task SendTeamspeakMessageToClient_does_not_throw_when_account_or_identities_are_null()
    {
        var mockQuery = new Mock<ITeamspeakQuery>();
        mockQuery.Setup(x => x.Configured).Returns(true);
        var mockVariables = new Mock<IVariablesService>();
        mockVariables.Setup(x => x.GetFeatureState("TEAMSPEAK")).Returns(true);

        var subject = new TeamspeakService(
            new Mock<IAccountContext>().Object,
            new Mock<IMongoDatabase>().Object,
            new Mock<IHubContext<TeamspeakClientsHub, ITeamspeakClientsClient>>().Object,
            mockQuery.Object,
            new Mock<ITeamspeakGroupService>().Object,
            mockVariables.Object,
            new Mock<IHostEnvironment>().Object
        );

        await subject.SendTeamspeakMessageToClient((DomainAccount)null, "hello");
        await subject.SendTeamspeakMessageToClient(new DomainAccount { TeamspeakIdentities = null }, "hello");

        mockQuery.Verify(x => x.GetClients(), Times.Never);
    }
}
