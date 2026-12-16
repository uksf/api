using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerCountCorrectionTests : GameServerProcessManagerTestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cleanup_RepublishesCountAfterRowUpdate(bool headless)
    {
        var instance = new TrackedProcess(7001, HeadlessClientStart, "test-boot", 50);
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "s1",
            Status = new GameServerStatus { Running = true }
        };
        if (headless) server.HeadlessClients = [instance];
        else TestProcess.Assign(server, instance);
        _servers.Add(server);
        var live = TestProcess.Sight(instance);
        _mockContext.Setup(x => x.Get()).Returns(() => _servers);
        var received = new List<int>();
        _mockServersClient.Setup(x => x.ReceiveInstanceCount(It.IsAny<int>())).Callback<int>(received.Add).Returns(Task.CompletedTask);
        _mockServersClient.Setup(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>()))
                          .Callback<GameServerUpdate>(update => received.Add(update.InstanceCount))
                          .Returns(Task.CompletedTask);

        await _sut.MonitorTickAsync();
        var extra = new DomainGameServer
        {
            Id = "s2",
            Name = "s2",
            Status = new GameServerStatus()
        };
        TestProcess.Assign(extra, new TrackedProcess(7002, HeadlessClientStart, "test-boot", 50));
        _servers.Add(extra);
        await _sut.PushServerUpdateAsync(extra);
        _servers.Remove(extra);
        live.Exit(instance.ProcessId);
        var tracked = await _sut.MonitorTickAsync();

        tracked.Should().BeEmpty();
        received.Should().StartWith(new[] { 1, 2 });
        received.Should().EndWith(0);
    }
}
