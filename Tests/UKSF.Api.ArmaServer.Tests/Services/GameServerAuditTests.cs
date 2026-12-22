using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerAuditTests
{
    [Fact]
    public async Task Create_edit_and_mod_changes_never_log_passwords()
    {
        var old = new DomainGameServer
        {
            Id = "s",
            Name = "Main",
            Password = "server-secret",
            AdminPassword = "admin-secret"
        };
        var updated = new DomainGameServer
        {
            Id = "s",
            Name = "Main",
            Password = "new-server-secret",
            AdminPassword = "new-admin-secret"
        };
        var servers = new Mock<IGameServersContext>();
        servers.Setup(x => x.Get()).Returns(new List<DomainGameServer>());
        servers.Setup(x => x.GetSingle("s")).Returns(old);
        var messages = new List<string>();
        var logger = new Mock<IUksfLogger>();
        logger.Setup(x => x.LogAudit(It.IsAny<string>(), It.IsAny<string>())).Callback<string, string>((message, _) => messages.Add(message));
        var service = new GameServersService(
            servers.Object,
            Mock.Of<IGameServerHelpers>(),
            Mock.Of<IVariablesService>(),
            Mock.Of<IVariablesContext>(),
            Mock.Of<IHubContext<ServersHub, IServersClient>>(),
            logger.Object
        );

        await service.AddServerAsync(old);
        await service.EditServerAsync(updated);
        await service.SetServerModsAsync("s", updated.WithoutSecrets());

        messages.Should().HaveCount(3);
        foreach (var message in messages)
        {
            message.Should().NotContain("server-secret").And.NotContain("admin-secret");
        }
    }
}
