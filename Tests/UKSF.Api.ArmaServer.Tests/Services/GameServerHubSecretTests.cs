using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Signalr.Clients;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerHubSecretTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task Both_hub_events_omit_passwords_and_leave_the_stored_server_unchanged()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Password = "join",
            AdminPassword = "admin"
        };
        _servers.Add(server);
        _mockContext.Setup(x => x.Get()).Returns(_servers);
        GameServerUpdate sent = null;
        GameServersUpdate sentAll = null;
        _mockServersClient.Setup(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>()))
                          .Callback<GameServerUpdate>(update => sent = update)
                          .Returns(Task.CompletedTask);
        _mockServersClient.Setup(x => x.ReceiveServersUpdate(It.IsAny<GameServersUpdate>()))
                          .Callback<GameServersUpdate>(update => sentAll = update)
                          .Returns(Task.CompletedTask);

        await _sut.PushServerUpdateAsync(server);
        await _sut.PushAllServersUpdateAsync();

        sent.Server.Password.Should().BeNull();
        sent.Server.AdminPassword.Should().BeNull();
        sentAll.Servers.Single().Password.Should().BeNull();
        sentAll.Servers.Single().AdminPassword.Should().BeNull();
        server.Password.Should().Be("join");
        server.AdminPassword.Should().Be("admin");
    }
}
