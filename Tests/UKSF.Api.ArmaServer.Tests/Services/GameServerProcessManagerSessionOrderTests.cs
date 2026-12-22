using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;
using UKSF.Api.ArmaServer.Tests;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerSessionOrderTests : GameServerProcessManagerTestBase
{
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly DomainGameServer _server;

    public GameServerProcessManagerSessionOrderTests()
    {
        _mockProcessUtilities.Setup(x => x.FindProcessById(_process.Id)).Returns(_process);
        _server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            Port = 2302,
            ApiPort = 2303,
            ProcessId = _process.Id,
            ProcessStartedAt = OwnedProcesses.CanonicalStartTime(_process.StartTime),
            Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "B" }
        };
        _servers.Add(_server);
        _mockContext.Setup(x => x.Get()).Returns(() => [_server]);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>()))
                    .Returns<Func<DomainGameServer, bool>>(match => _servers.Find(match.Invoke));
    }

    [Fact]
    public async Task MissionEnd_WhileAStartHoldsTheServer_WaitsForEveryStartEffect()
    {
        var order = new List<string>();
        var captureEntered = new TaskCompletionSource();
        var releaseCapture = new TaskCompletionSource();
        _mockOpSessionCaptureService.Setup(x => x.CaptureStartedAsync("s1", "C"))
                                    .Returns(async () =>
                                        {
                                            captureEntered.SetResult();
                                            await releaseCapture.Task;
                                        }
                                    );

        var start = _sut.RecordMissionSessionAsync(
            2303,
            "C",
            started: true,
            null,
            () =>
            {
                order.Add("start effects");
                return Task.CompletedTask;
            }
        );
        await captureEntered.Task;
        var end = _sut.RecordMissionSessionAsync(
            2303,
            "C",
            started: false,
            null,
            () =>
            {
                order.Add("end effects");
                return Task.CompletedTask;
            }
        );
        await Task.Delay(50);
        releaseCapture.SetResult();
        await Task.WhenAll(start, end);

        order.Should().Equal("start effects", "end effects");
        _server.Status.CurrentMissionSessionId.Should().BeNull();
    }

    [Fact]
    public async Task MissionEnd_ForAServerWhoseRecordIsGone_StillEndsTheStatistics()
    {
        _servers.Clear();
        var ended = false;

        await _sut.RecordMissionSessionAsync(
            2303,
            "B",
            started: false,
            null,
            () =>
            {
                ended = true;
                return Task.CompletedTask;
            }
        );

        ended.Should().BeTrue();
    }

    [Fact]
    public async Task RecordMissionStart_ForASessionThatAlreadyEnded_IsRejectedWithoutSideEffects()
    {
        _mockMissionSessionService.Setup(x => x.GetSessionAsync("A")).ReturnsAsync(new MissionSession { SessionId = "A", MissionEnded = DateTime.UtcNow });

        var accepted = await _sut.RecordMissionSessionAsync(2303, "A", started: true, null, () => Task.CompletedTask);

        accepted.Should().BeFalse();
        _server.Status.CurrentMissionSessionId.Should().Be("B");
        _mockOpSessionCaptureService.Verify(x => x.CaptureStartedAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task RecordMissionStart_ForALiveSession_MakesItCurrentAndCapturesTheCampaignMission()
    {
        var accepted = await _sut.RecordMissionSessionAsync(2303, "C", started: true, null, () => Task.CompletedTask);

        accepted.Should().BeTrue();
        _server.Status.CurrentMissionSessionId.Should().Be("C");
        _mockOpSessionCaptureService.Verify(x => x.CaptureStartedAsync("s1", "C"), Times.Once);
    }

    [Fact]
    public async Task RecordMissionStart_FromAnOlderProcess_IsRejected()
    {
        var accepted = await _sut.RecordMissionSessionAsync(2303, "C", started: true, _server.ProcessStartedAt!.Value.AddMinutes(-1), () => Task.CompletedTask);

        accepted.Should().BeFalse();
        _server.Status.CurrentMissionSessionId.Should().Be("B");
        _mockOpSessionCaptureService.Verify(x => x.CaptureStartedAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }
}
