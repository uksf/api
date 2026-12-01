using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Moq;
using UKSF.Api.ArmaServer.Commands;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Commands;

public class UpdateServerInfrastructureCommandTests
{
    private readonly Mock<ISteamCmdService> _steamCmdService = new();
    private readonly Mock<IVariablesService> _variablesService = new();
    private readonly Mock<IGameServerHelpers> _gameServerHelpers = new();
    private readonly UpdateServerInfrastructureCommand _subject;

    public UpdateServerInfrastructureCommandTests()
    {
        _variablesService.Setup(x => x.GetVariable("SERVER_INFRA_UPDATING")).Returns(new DomainVariableItem { Key = "SERVER_INFRA_UPDATING", Item = false });
        var serversHub = new Mock<IHubContext<ServersHub, IServersClient>>();
        serversHub.Setup(x => x.Clients.All).Returns(new Mock<IServersClient>().Object);
        _subject = new UpdateServerInfrastructureCommand(
            _steamCmdService.Object,
            new Mock<IVariablesContext>().Object,
            _variablesService.Object,
            _gameServerHelpers.Object,
            serversHub.Object,
            new Mock<IUksfLogger>().Object
        );
    }

    [Fact]
    public async Task ExecuteAsync_WhenAnotherEnvironmentsServerIsRunning_RefusesToOverwriteSharedBinaries()
    {
        _gameServerHelpers.Setup(x => x.GetArmaProcessesWithCommandLine())
                          .Returns([new ProcessCommandLineInfo(1001, "-port=2302 -apiUrl=\"http://127.0.0.1:5600\"")]);

        var act = () => _subject.ExecuteAsync();

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("*servers running*");
        _steamCmdService.Verify(x => x.UpdateServer(), Times.Never);
    }

    [Theory]
    [InlineData("arma3server_x64.exe", true, true)]
    [InlineData("steam_api64.DLL", true, true)]
    [InlineData("arma3server_x64", true, false)]
    [InlineData("steam_appid.txt", true, false)]
    [InlineData("arma3server_x64", false, true)]
    [InlineData("arma3server", false, true)]
    [InlineData("steamclient.so", false, true)]
    [InlineData("libsteam_api.so", false, true)]
    [InlineData("arma3server_x64.exe", false, false)]
    [InlineData("steam_api64.dll", false, false)]
    [InlineData("steam_appid.txt", false, false)]
    [InlineData("readme", false, false)]
    public void IsServerBinary_SelectsThePlatformsServerFiles(string fileName, bool windows, bool expected)
    {
        UpdateServerInfrastructureCommand.IsServerBinary(fileName, windows).Should().Be(expected);
    }

    [Fact]
    public async Task ExecuteAsync_CopiesThisPlatformsServerBinariesIntoEveryEnvironment()
    {
        var root = Directory.CreateTempSubdirectory("uksf-infra-").FullName;
        try
        {
            var infra = Directory.CreateDirectory(Path.Join(root, "infra")).FullName;
            var binary = OperatingSystem.IsWindows() ? "arma3server_x64.exe" : "arma3server_x64";
            var library = OperatingSystem.IsWindows() ? "steam_api64.dll" : "libsteam_api.so";
            foreach (var name in new[] { binary, library, "steam_appid.txt" })
            {
                await File.WriteAllTextAsync(Path.Join(infra, name), name);
            }

            SetPathVariable("SERVER_INFRA_PATH", infra);
            var environments = new[] { "SERVER_PATH_RELEASE", "SERVER_PATH_RC", "SERVER_PATH_DEV" }.Select(key =>
                                                                                                       {
                                                                                                           var path = Directory
                                                                                                               .CreateDirectory(Path.Join(root, key))
                                                                                                               .FullName;
                                                                                                           SetPathVariable(key, path);
                                                                                                           return path;
                                                                                                       }
                                                                                                   )
                                                                                                   .ToList();
            _gameServerHelpers.Setup(x => x.GetArmaProcessesWithCommandLine()).Returns([]);
            _steamCmdService.Setup(x => x.UpdateServer()).ReturnsAsync("updated");

            var result = await _subject.ExecuteAsync();

            result.Should().Be("updated");
            foreach (var environment in environments)
            {
                Directory.GetFiles(environment).Select(Path.GetFileName).Should().BeEquivalentTo(binary, library);
                (await File.ReadAllTextAsync(Path.Join(environment, binary))).Should().Be(binary);
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private void SetPathVariable(string key, string path)
    {
        _variablesService.Setup(x => x.GetVariable(key)).Returns(new DomainVariableItem { Key = key, Item = path });
    }
}
