using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public class GameServerDeletedEditTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EditDeletedServer_RequestsReloadWithoutBroadcast(bool deletedBeforeEdit)
    {
        var server = new DomainGameServer { Id = "s1", Name = "Server" };
        var existing = deletedBeforeEdit ? null : server;
        var context = new Mock<IGameServersContext>();
        context.Setup(x => x.GetSingle("s1")).Returns(() => existing);
        context.Setup(x => x.Update("s1", It.IsAny<UpdateDefinition<DomainGameServer>>()))
               .Returns(() =>
                   {
                       existing = null;
                       return Task.CompletedTask;
                   }
               );
        var service = new GameServersService(context.Object, null, null, null, null, Mock.Of<IUksfLogger>());
        var manager = new Mock<IGameServerProcessManager>();
        var controller = new GameServersController(service, manager.Object, null, null, null, null, null, null);

        var act = () => controller.EditGameServer(server);

        var error = await act.Should().ThrowAsync<BadRequestException>();
        error.Which.Message.Should().Be("The server no longer exists. Reload the page");
        manager.Verify(x => x.PushServerUpdateAsync(It.IsAny<DomainGameServer>()), Times.Never);
    }
}
