using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerMonitorOrphanStopTests : GameServerProcessManagerTestBase
{
    private const string UnstoppedWarning = "'Test' has no dedicated server, but its headless clients PIDs 5001 could not be stopped. Stop them on the host";

    private static readonly TrackedProcess Dedicated = new(1234, HeadlessClientStart);
    private static readonly TrackedProcess HeadlessClient = new(5001, HeadlessClientStart);

    private readonly DomainGameServer _server = new() { Id = "s1", Name = "Test" };
    private readonly List<int> _signalled = [];
    private readonly Dictionary<Process, int> _opened = [];
    private List<TrackedProcess> _live = [];

    public GameServerMonitorOrphanStopTests()
    {
        _servers.Add(_server);
        _mockContext.Setup(x => x.Get()).Returns(() => _servers);
        _mockProcessUtilities.Setup(x => x.FindProcessById(It.IsAny<int>()))
                             .Returns<int>(processId =>
                                 {
                                     var process = TestProcess.Exited();
                                     _opened[process] = processId;
                                     return process;
                                 }
                             );
        _mockProcessUtilities.Setup(x => x.KillProcess(It.IsAny<Process>()))
                             .Callback<Process>(process =>
                                 {
                                     _signalled.Add(_opened[process]);
                                     _live.Exit(_opened[process]);
                                 }
                             );
    }

    [Fact]
    public async Task DedicatedGoneWithLiveHeadlessClient_StopsTheHeadlessClientAndFreesTheRow()
    {
        _live = TestProcess.Sight(HeadlessClient);
        TestProcess.Assign(_server, Dedicated);
        _server.HeadlessClients = [HeadlessClient];

        await _sut.CheckServer(_server);

        _signalled.Should().Equal(5001);
        _server.HeadlessClients.Should().BeEmpty();
        _server.ProcessId.Should().BeNull();
        _mockLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task DedicatedGoneWithTwoLiveHeadlessClients_PublishesTheOfflineRowWithoutThemLast()
    {
        var second = new TrackedProcess(5002, HeadlessClientStart);
        _live = TestProcess.Sight(HeadlessClient, second);
        TestProcess.Assign(_server, Dedicated);
        _server.HeadlessClients = [HeadlessClient, second];
        var published = new List<List<int>>();
        _mockServersClient.Setup(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>()))
                          .Callback<GameServerUpdate>(update => published.Add(update.Server.HeadlessClients.Select(x => x.ProcessId).ToList()))
                          .Returns(Task.CompletedTask);

        await _sut.MonitorTickAsync();

        _signalled.Should().BeEquivalentTo([5001, 5002]);
        published.Should().NotBeEmpty();
        published[^1].Should().BeEmpty();
    }

    [Fact]
    public async Task ClearedRowWithLiveHeadlessClient_StopsTheHeadlessClient()
    {
        _live = TestProcess.Sight(HeadlessClient);
        _server.HeadlessClients = [HeadlessClient];

        await _sut.CheckServer(_server);

        _signalled.Should().Equal(5001);
        _server.HeadlessClients.Should().BeEmpty();
    }

    [Fact]
    public async Task LiveDedicatedWithLiveHeadlessClient_SignalsNothing()
    {
        _live = TestProcess.Sight(Dedicated, HeadlessClient);
        TestProcess.Assign(_server, Dedicated);
        _server.HeadlessClients = [HeadlessClient];

        await _sut.CheckServer(_server);
        await _sut.CheckServer(_server);

        _signalled.Should().BeEmpty();
        _server.HeadlessClients.Should().Equal(HeadlessClient);
        _mockLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task HeadlessClientWithoutReadableIdentity_IsNotSignalledAndWarnsOnce()
    {
        var unidentified = new TrackedProcess(5001, default);
        _live = TestProcess.Sight(HeadlessClient);
        TestProcess.Assign(_server, Dedicated);
        _server.HeadlessClients = [unidentified];

        await _sut.CheckServer(_server);
        await _sut.CheckServer(_server);

        _signalled.Should().BeEmpty();
        _server.HeadlessClients.Should().Equal(unidentified);
        _mockLogger.Verify(x => x.LogWarning(UnstoppedWarning), Times.Once);
        _mockLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task DedicatedGoneWithoutHeadlessClients_SignalsNothing()
    {
        _live = TestProcess.Sight();
        TestProcess.Assign(_server, Dedicated);

        await _sut.CheckServer(_server);

        _signalled.Should().BeEmpty();
        _mockLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Never);
    }
}
