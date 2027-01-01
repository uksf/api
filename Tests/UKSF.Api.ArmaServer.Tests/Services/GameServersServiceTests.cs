using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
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
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServersServiceTests
{
    private readonly Mock<IGameServerHelpers> _mockGameServerHelpers = new();
    private readonly Mock<IGameServersContext> _mockGameServersContext = new();
    private readonly Mock<IVariablesService> _mockVariablesService = new();
    private readonly Mock<IVariablesContext> _mockVariablesContext = new();
    private readonly Mock<IHubContext<ServersHub, IServersClient>> _mockServersHub = new();
    private readonly Mock<IUksfLogger> _mockLogger = new();

    private readonly GameServersService _subject;

    public GameServersServiceTests()
    {
        var mockClients = new Mock<IServersClient>();
        var mockHubClients = new Mock<IHubClients<IServersClient>>();
        mockHubClients.Setup(x => x.All).Returns(mockClients.Object);
        _mockServersHub.Setup(x => x.Clients).Returns(mockHubClients.Object);

        _subject = new GameServersService(
            _mockGameServersContext.Object,
            _mockGameServerHelpers.Object,
            _mockVariablesService.Object,
            _mockVariablesContext.Object,
            _mockServersHub.Object,
            _mockLogger.Object
        );
    }

    [Fact]
    public void GetServers_ShouldReturnAllServers()
    {
        var servers = new List<DomainGameServer> { new() { Id = "s1", Name = "Server 1" }, new() { Id = "s2", Name = "Server 2" } };
        _mockGameServersContext.Setup(x => x.Get()).Returns(servers);

        var result = _subject.GetServers();

        result.Should().HaveCount(2);
        result.Should().BeEquivalentTo(servers);
    }

    [Fact]
    public void GetServer_ShouldReturnSingleServer()
    {
        var server = new DomainGameServer { Id = "s1", Name = "Server 1" };
        _mockGameServersContext.Setup(x => x.GetSingle("s1")).Returns(server);

        var result = _subject.GetServer("s1");

        result.Should().Be(server);
    }

    [Fact]
    public async Task AddServerAsync_ShouldSetOrderAndAdd()
    {
        var existingServers = new List<DomainGameServer> { new() { Id = "s1", Order = 0 }, new() { Id = "s2", Order = 1 } };
        _mockGameServersContext.Setup(x => x.Get()).Returns(existingServers);

        var newServer = new DomainGameServer { Id = "s3", Name = "New Server" };

        await _subject.AddServerAsync(newServer);

        newServer.Order.Should().Be(2);
        _mockGameServersContext.Verify(x => x.Add(newServer), Times.Once);
    }

    [Fact]
    public async Task SetServerModsAsync_WhenServerMissing_ThrowsBadRequest()
    {
        var act = () => _subject.SetServerModsAsync("missing", new DomainGameServer());

        await act.Should().ThrowAsync<UKSF.Api.Core.Exceptions.BadRequestException>();
    }

    [Fact]
    public void GetAvailableMods_WhenServerMissing_ThrowsBadRequest()
    {
        var act = () => _subject.GetAvailableMods("missing");

        act.Should().Throw<UKSF.Api.Core.Exceptions.BadRequestException>();
    }

    [Fact]
    public void ResetServerMods_WhenServerMissing_ThrowsBadRequest()
    {
        var act = () => _subject.ResetServerMods("missing");

        act.Should().Throw<UKSF.Api.Core.Exceptions.BadRequestException>();
    }

    [Fact]
    public void Mods_AreListedByNameWithNestedModsAndExtraFoldersLast()
    {
        var root = Directory.CreateTempSubdirectory("mod-order-").FullName;
        try
        {
            var repo = Path.Join(root, "Repo");
            var extra = Path.Join(root, "Extra");
            string[] folders =
            [
                "@uksf_dependencies", "@CUP_Weapons", "@uksf_ace", "@uksf_ace/optionals/@ace_tracers", "@uksf_ace/optionals/@ace_particles", "@Jbad", "@CBA_A3",
                "@uksf",
                "@CUP_Terrains_Maps_2", "@CUP_Terrains_Maps"
            ];
            foreach (var folder in folders.Select(x => Path.Join(repo, x)).Append(Path.Join(extra, "@ocap")).Append(Path.Join(extra, "@KAT")))
            {
                Directory.CreateDirectory(Path.Join(folder, "addons"));
                File.WriteAllText(Path.Join(folder, "addons", "main.pbo"), "");
            }

            _mockGameServersContext.Setup(x => x.GetSingle("s1")).Returns(new DomainGameServer { Id = "s1", Environment = GameEnvironment.Release });
            _mockGameServerHelpers.Setup(x => x.GetGameServerExecutablePath(It.IsAny<DomainGameServer>())).Returns(Path.Join(root, "arma3server"));
            _mockGameServerHelpers.Setup(x => x.GetGameServerModsPaths(GameEnvironment.Release)).Returns(repo);
            _mockGameServerHelpers.Setup(x => x.GetGameServerExtraModsPaths()).Returns([extra]);
            _mockGameServerHelpers.Setup(x => x.GetDlcModFoldersRegexString()).Returns("(?<!.)(vn)(?!.)");

            string[] repoMods = ["@CBA_A3", "@CUP_Terrains_Maps", "@CUP_Terrains_Maps_2", "@CUP_Weapons", "@Jbad", "@uksf", "@uksf_ace", "@uksf_dependencies"];
            _subject.GetAvailableMods("s1").Select(x => x.Name).Should().Equal([.. repoMods, "@ace_particles", "@ace_tracers", "@KAT", "@ocap"]);
            _subject.GetEnvironmentMods(GameEnvironment.Release).Select(x => x.Name).Should().Equal(repoMods);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void GetDisabledState_ShouldReturnVariableValue()
    {
        var variable = new DomainVariableItem { Key = "SERVER_CONTROL_DISABLED", Item = "true" };
        _mockVariablesService.Setup(x => x.GetVariable("SERVER_CONTROL_DISABLED")).Returns(variable);

        var result = _subject.GetDisabledState();

        result.Should().BeTrue();
    }

    [Fact]
    public async Task SetDisabledStateAsync_ShouldUpdateVariableAndPushToHub()
    {
        await _subject.SetDisabledStateAsync(true);

        _mockVariablesContext.Verify(x => x.Update("SERVER_CONTROL_DISABLED", true), Times.Once);
        _mockServersHub.Verify(x => x.Clients.All.ReceiveDisabledState(true), Times.Once);
    }
}

internal class MockHttpMessageHandler(System.Net.HttpStatusCode statusCode) : HttpMessageHandler
{
    public int RequestCount { get; private set; }
    public string LastRequestUri { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
    {
        RequestCount++;
        LastRequestUri = request.RequestUri?.ToString();
        return Task.FromResult(new HttpResponseMessage(statusCode));
    }
}
