using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using Microsoft.AspNetCore.SignalR;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerUniquenessTests
{
    private readonly Mock<IGameServersContext> _servers = new();
    private readonly GameServersService _service;

    public GameServerUniquenessTests()
    {
        _service = new GameServersService(
            _servers.Object,
            new Mock<IGameServerHelpers>().Object,
            new Mock<IVariablesService>().Object,
            new Mock<IVariablesContext>().Object,
            new Mock<IHubContext<ServersHub, IServersClient>>().Object,
            new Mock<IUksfLogger>().Object
        );
    }

    [Fact]
    public async Task Add_rejects_a_name_already_in_use()
    {
        _servers.Setup(x => x.GetSingle(It.IsAny<System.Func<DomainGameServer, bool>>())).Returns(new DomainGameServer { Id = "s1", Name = "Main" });

        var act = () => _service.AddServerAsync(new DomainGameServer { Name = "Main", ApiPort = 7000 });

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("That name is already in use");
    }

    [Theory]
    [InlineData("killall")]
    [InlineData("stopall")]
    public async Task Add_rejects_a_reserved_name(string name)
    {
        var act = () => _service.AddServerAsync(new DomainGameServer { Name = name, ApiPort = 7000 });

        await act.Should().ThrowAsync<BadRequestException>().WithMessage($"{name} is a reserved server name");
    }
}
