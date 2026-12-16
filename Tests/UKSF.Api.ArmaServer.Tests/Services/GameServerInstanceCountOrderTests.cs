using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerInstanceCountOrderTests : GameServerProcessManagerTestBase
{
    [Theory]
    [InlineData(1, 3)]
    [InlineData(3, 1)]
    public async Task Heartbeat_AfterALifecyclePublicationOverlapsAMonitorCount_KeepsTheNewerCount(int older, int newer)
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ApiPort = 2303,
            ProcessId = 1,
            Status = new GameServerStatus { Running = true }
        };
        _servers.Add(server);
        var reads = 0;
        _mockContext.Setup(x => x.Get())
                    .Returns(() =>
                        {
                            switch (++reads)
                            {
                                case 1: return new List<DomainGameServer>();
                                case 2:
                                    var stale = Instances(older);
                                    _sut.PushServerUpdateAsync(server).GetAwaiter().GetResult();
                                    return stale;
                                default: return Instances(newer);
                            }
                        }
                    );

        await _sut.MonitorTickAsync();
        await _sut.HandleServerStatusAsync(2303, new Dictionary<string, object> { ["map"] = "Altis" });

        _mockServersClient.Verify(x => x.ReceiveServerUpdate(It.Is<GameServerUpdate>(update => update.InstanceCount == newer)), Times.Exactly(2));
        _mockServersClient.Verify(x => x.ReceiveServerUpdate(It.Is<GameServerUpdate>(update => update.InstanceCount == older)), Times.Never);
        _mockServersClient.Verify(x => x.ReceiveInstanceCount(older), Times.Never);
    }

    private static List<DomainGameServer> Instances(int count) =>
        Enumerable.Range(0, count).Select(index => new DomainGameServer { Id = $"instance-{index}", ProcessId = 100 + index }).ToList();
}
