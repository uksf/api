using System.Collections.Generic;
using System.Threading.Tasks;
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

public class GameServersServiceAuditTests
{
    private readonly Mock<IGameServersContext> _mockGameServersContext = new();
    private readonly Mock<IUksfLogger> _mockLogger = new();
    private readonly List<string> _audits = [];
    private readonly GameServersService _subject;

    public GameServersServiceAuditTests()
    {
        var mockHubClients = new Mock<IHubClients<IServersClient>>();
        mockHubClients.Setup(x => x.All).Returns(new Mock<IServersClient>().Object);
        var mockServersHub = new Mock<IHubContext<ServersHub, IServersClient>>();
        mockServersHub.Setup(x => x.Clients).Returns(mockHubClients.Object);
        _mockGameServersContext.Setup(x => x.Get()).Returns([]);
        _mockLogger.Setup(x => x.LogAudit(It.IsAny<string>(), It.IsAny<string>())).Callback<string, string>((message, _) => _audits.Add(message));

        _subject = new GameServersService(
            _mockGameServersContext.Object,
            new Mock<IGameServerHelpers>().Object,
            new Mock<IVariablesService>().Object,
            new Mock<IVariablesContext>().Object,
            mockServersHub.Object,
            _mockLogger.Object
        );
    }

    private static DomainGameServer Server(string password, string adminPassword) =>
        new()
        {
            Id = "s1",
            Name = "Main",
            Port = 2302,
            ApiPort = 2310,
            Password = password,
            AdminPassword = adminPassword
        };

    [Fact]
    public async Task AddServer_AuditsTheServerWithoutItsPasswords()
    {
        await _subject.AddServerAsync(Server("join-secret", "admin-secret"));

        Assert.Equal(["Server added 'Main' (id s1, port 2302, API port 2310)"], _audits);
    }

    [Fact]
    public async Task EditServer_WhenThePasswordsChange_AuditsThatACredentialChangedWithoutTheValues()
    {
        _mockGameServersContext.Setup(x => x.GetSingle("s1")).Returns(Server("old-join", "old-admin"));

        await _subject.EditServerAsync(Server("new-join", "new-admin"));

        Assert.Equal(["Game server 'Main' updated:\n\t'AdminPassword' changed\n\t'Password' changed"], _audits);
    }
}
