using System.Collections.Generic;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Conventions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerHelpersBsonAutoInitTests
{
    private const string WithoutAutoInit =
        "-config=\"/srv/SERVER_PATH_CONFIGS\\arma-run-test.cfg\" -profiles=\"/srv/SERVER_PATH_PROFILES\\arma-run-test\" -cfg=\"/srv/SERVER_PATH_PERF\" -name=arma-run-test -port=2799 -apiport=\"7799\" -apiUrl=\"http://127.0.0.1:5799\"   -bandwidthAlg=2 -hugepages -loadMissionToMemory -filePatching -limitFPS=200";

    private const string WithAutoInit = WithoutAutoInit + " -autoInit";

    private readonly GameServerHelpers _sut;

    public GameServerHelpersBsonAutoInitTests()
    {
        ConventionRegistry.Register(
            "ProductionConventions",
            new ConventionPack
            {
                new IgnoreExtraElementsConvention(true),
                new IgnoreIfNullConvention(true),
                new CamelCaseElementNameConvention()
            },
            _ => true
        );

        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetVariable(It.IsAny<string>())).Returns<string>(key => new DomainVariableItem { Key = key, Item = $"/srv/{key}" });
        var configuration = new ConfigurationBuilder()
                            .AddInMemoryCollection(new Dictionary<string, string> { ["Kestrel:Endpoints:Http:Url"] = "http://127.0.0.1:5799" })
                            .Build();
        _sut = new GameServerHelpers(variables.Object, new Mock<IProcessUtilities>().Object, new Mock<IUksfLogger>().Object, configuration);
    }

    [Fact]
    public void OldBsonWithoutAutoInit_FormatsWithoutTheFlag()
    {
        var server = Deserialize(BaseDocument());

        server.AutoInit.Should().BeFalse();
        _sut.FormatGameServerLaunchArguments(server).Should().Be(WithoutAutoInit);
    }

    [Fact]
    public void ExplicitFalse_FormatsWithoutTheFlag()
    {
        var document = BaseDocument();
        document["autoInit"] = false;

        var server = Deserialize(document);

        server.AutoInit.Should().BeFalse();
        _sut.FormatGameServerLaunchArguments(server).Should().Be(WithoutAutoInit);
    }

    [Fact]
    public void ExplicitTrue_FormatsWithTheFlag()
    {
        var document = BaseDocument();
        document["autoInit"] = true;

        var server = Deserialize(document);

        server.AutoInit.Should().BeTrue();
        _sut.FormatGameServerLaunchArguments(server).Should().Be(WithAutoInit);
    }

    private static BsonDocument BaseDocument()
    {
        return new BsonDocument
        {
            { "name", "arma-run-test" },
            { "profileName", "arma-run-test" },
            { "environment", 2 },
            { "port", 2799 },
            { "apiPort", 7799 },
            { "mods", new BsonArray() },
            { "serverMods", new BsonArray() },
            { "legacyFlag", "ignored" }
        };
    }

    private static DomainGameServer Deserialize(BsonDocument document)
    {
        return BsonSerializer.Deserialize<DomainGameServer>(document);
    }
}
