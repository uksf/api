using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerGracefulStopTests : GameServerProcessManagerTestBase
{
    [Theory]
    [InlineData(true, false, "session", StopPhase.None, true)]
    [InlineData(false, true, null, StopPhase.None, false)]
    [InlineData(true, false, null, StopPhase.None, false)]
    [InlineData(true, false, "session", StopPhase.Ending, false)]
    public async Task GracefulStopNeverKills(bool running, bool launching, string session, StopPhase phase, bool expected)
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ProcessId = 1234,
            Status = new GameServerStatus
            {
                Running = running,
                Launching = launching,
                CurrentMissionSessionId = session,
                StopPhase = phase
            }
        };
        _servers.Add(server);

        var started = await _sut.StopGracefullyAsync(server);

        started.Should().Be(expected);
        server.ProcessId.Should().Be(1234);
        server.Status.StopPhase.Should().Be(expected ? StopPhase.Ending : phase);
        _mockProcessUtilities.Verify(x => x.KillOwned(It.IsAny<TrackedProcess>()), Times.Never);
    }
}
