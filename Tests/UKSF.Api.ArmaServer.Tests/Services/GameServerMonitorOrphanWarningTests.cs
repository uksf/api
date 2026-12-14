using System.Collections.Generic;
using System.Threading.Tasks;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerMonitorOrphanWarningTests : GameServerProcessManagerTestBase
{
    private const string OrphanWarning =
        "'Test' has no dedicated server, but its headless clients are still running (PIDs 5001). Use Kill all on the servers page if they are not needed";

    private static readonly TrackedProcess Dedicated = new(1234, HeadlessClientStart);
    private static readonly TrackedProcess HeadlessClient = new(5001, HeadlessClientStart);

    private readonly DomainGameServer _server = new() { Id = "s1", Name = "Test" };

    public GameServerMonitorOrphanWarningTests()
    {
        _servers.Add(_server);
        _mockContext.Setup(x => x.Get()).Returns(() => _servers);
    }

    [Fact]
    public async Task DedicatedGoneWithLiveHeadlessClient_WarnsOnceAcrossChecks()
    {
        TestProcess.Sight(HeadlessClient);
        TestProcess.Assign(_server, Dedicated);
        _server.HeadlessClients = [HeadlessClient];

        await _sut.CheckServer(_server);
        await _sut.CheckServer(_server);

        _mockLogger.Verify(x => x.LogWarning(OrphanWarning), Times.Once);
        _mockLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task DedicatedGoneWithoutHeadlessClients_DoesNotWarn()
    {
        TestProcess.Sight();
        TestProcess.Assign(_server, Dedicated);

        await _sut.CheckServer(_server);
        await _sut.CheckServer(_server);

        _mockLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task LiveDedicatedWithLiveHeadlessClient_DoesNotWarn()
    {
        TestProcess.Sight(Dedicated, HeadlessClient);
        TestProcess.Assign(_server, Dedicated);
        _server.HeadlessClients = [HeadlessClient];

        await _sut.CheckServer(_server);
        await _sut.CheckServer(_server);

        _mockLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task OrphanedAgainAfterHeadlessClientsExited_WarnsAgain()
    {
        var live = TestProcess.Sight(HeadlessClient);
        TestProcess.Assign(_server, Dedicated);
        _server.HeadlessClients = [HeadlessClient];
        await _sut.CheckServer(_server);

        live.Exit(HeadlessClient.ProcessId);
        await _sut.CheckServer(_server);

        lock (live)
        {
            live.Add(HeadlessClient);
        }

        TestProcess.Assign(_server, Dedicated);
        _server.HeadlessClients = new List<TrackedProcess> { HeadlessClient };
        await _sut.CheckServer(_server);
        await _sut.CheckServer(_server);

        _mockLogger.Verify(x => x.LogWarning(OrphanWarning), Times.Exactly(2));
        _mockLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Exactly(2));
    }
}
