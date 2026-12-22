using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerStopUnidentifiedTests : GameServerProcessManagerTestBase
{
    private static readonly TrackedProcess Dedicated = new(1234, HeadlessClientStart);
    private static readonly TrackedProcess HeadlessClient = new(5001, HeadlessClientStart);

    private readonly DomainGameServer _server = new()
    {
        Id = "s1",
        Name = "Test",
        ProcessId = Dedicated.ProcessId,
        HeadlessClients = [HeadlessClient],
        Status = new GameServerStatus { Running = true, Mission = "" }
    };

    private readonly List<int> _signalled = [];
    private readonly Dictionary<Process, int> _opened = [];
    private List<TrackedProcess> _live = [];

    public GameServerStopUnidentifiedTests()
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
    public async Task Stop_WhileTheUnidentifiedDedicatedPidIsPresent_KeepsTheServerAndItsHeadlessClientThroughAMonitorTick()
    {
        _live = TestProcess.Sight(Dedicated, HeadlessClient);

        await _sut.StopServerAsync(_server);
        await _sut.MonitorTickAsync();

        _signalled.Should().BeEmpty();
        _server.ProcessId.Should().Be(1234);
        _server.HeadlessClients.Should().Equal(HeadlessClient);
        _mockHttpClientFactory.Verify(x => x.CreateClient(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Stop_WhenTheUnidentifiedDedicatedPidIsAbsent_ClearsTheRowAndStopsTheHeadlessClient()
    {
        _live = TestProcess.Sight(HeadlessClient);

        await _sut.StopServerAsync(_server);

        _signalled.Should().Equal(5001);
        _server.ProcessId.Should().BeNull();
        _server.HeadlessClients.Should().BeEmpty();
        _server.Status.Running.Should().BeFalse();
        _mockHttpClientFactory.Verify(x => x.CreateClient(It.IsAny<string>()), Times.Never);
    }
}
