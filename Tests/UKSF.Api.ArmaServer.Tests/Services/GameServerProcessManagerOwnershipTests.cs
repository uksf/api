using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerOwnershipTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task StopServerAsync_DoesNotSendShutdownToAnApiPortNoOwnedProcessListensOn()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ApiPort = 2403,
            Status = new GameServerStatus { Running = true }
        };
        _servers.Add(server);
        _mockHttpClientFactory.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(new HttpClient(new MockHttpMessageHandler(HttpStatusCode.OK)));

        await _sut.StopServerAsync(server);

        _mockHttpClientFactory.Verify(x => x.CreateClient(It.IsAny<string>()), Times.Never);
    }
}
