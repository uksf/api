using System.Collections.Generic;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerHelpersApiUrlTests
{
    private static (string Server, string HeadlessClient) LaunchArguments(Dictionary<string, string> settings)
    {
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetVariable(It.IsAny<string>())).Returns((string key) => new DomainVariableItem { Key = key, Item = "HC1" });
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var helpers = new GameServerHelpers(variables.Object, new Mock<IProcessUtilities>().Object, new Mock<IUksfLogger>().Object, configuration);
        var server = new DomainGameServer
        {
            Name = "Server1",
            ProfileName = "Profile",
            Port = 2302,
            ApiPort = 2303,
            Mods = [],
            ServerMods = []
        };
        return (helpers.FormatGameServerLaunchArguments(server), helpers.FormatHeadlessClientLaunchArguments(server, 0));
    }

    [Fact]
    public void ConfiguredGameServerApiUrl_IsPassedToTheServerAndItsHeadlessClients()
    {
        var (server, headlessClient) = LaunchArguments(
            new Dictionary<string, string> { ["Kestrel:Endpoints:Http:Url"] = "http://localhost:5500", ["GameServers:ApiUrl"] = "http://127.0.0.1:6600" }
        );

        server.Should().Contain("-apiUrl=\"http://127.0.0.1:6600\"");
        headlessClient.Should().Contain("-apiUrl=\"http://127.0.0.1:6600\"");
    }

    [Fact]
    public void WithoutAGameServerApiUrl_TheKestrelUrlIsPassed()
    {
        var (server, headlessClient) = LaunchArguments(new Dictionary<string, string> { ["Kestrel:Endpoints:Http:Url"] = "http://localhost:5500" });

        server.Should().Contain("-apiUrl=\"http://127.0.0.1:5500\"");
        headlessClient.Should().Contain("-apiUrl=\"http://127.0.0.1:5500\"");
    }
}
