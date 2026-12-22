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

public class GameServerHelpersAutoInitTests
{
    private readonly GameServerHelpers _sut;

    public GameServerHelpersAutoInitTests()
    {
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetVariable(It.IsAny<string>())).Returns<string>(key => new DomainVariableItem { Key = key, Item = $"/srv/{key}" });
        var configuration = new ConfigurationBuilder()
                            .AddInMemoryCollection(new Dictionary<string, string> { ["Kestrel:Endpoints:Http:Url"] = "http://127.0.0.1:5799" })
                            .Build();
        _sut = new GameServerHelpers(variables.Object, new Mock<IProcessUtilities>().Object, new Mock<IUksfLogger>().Object, configuration);
    }

    [Fact]
    public void AutoInit_Defaults_False()
    {
        new DomainGameServer().AutoInit.Should().BeFalse();
    }

    [Fact]
    public void FormatGameServerLaunchArguments_Omits_AutoInit_When_False()
    {
        var result = _sut.FormatGameServerLaunchArguments(Server(false));

        result.Should().NotContain("-autoInit");
    }

    [Fact]
    public void FormatGameServerLaunchArguments_Appends_AutoInit_Only_When_True()
    {
        var omitted = _sut.FormatGameServerLaunchArguments(Server(false));
        var included = _sut.FormatGameServerLaunchArguments(Server(true));

        omitted.Should().NotContain("-autoInit");
        included.Should().EndWith(" -autoInit");
        included.Should().Be(omitted + " -autoInit");
    }

    private static DomainGameServer Server(bool autoInit)
    {
        return new DomainGameServer
        {
            Name = "arma-run-test",
            ProfileName = "arma-run-test",
            Environment = GameEnvironment.Development,
            Port = 2799,
            ApiPort = 7799,
            AutoInit = autoInit,
            Mods = [],
            ServerMods = []
        };
    }
}
