using System;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class MissionStatsServiceTests
{
    private readonly Mock<IMissionSessionsContext> _mockSessionsContext = new();
    private readonly Mock<IPerformanceService> _mockPerformanceService = new();
    private readonly Mock<IUksfLogger> _mockLogger = new();

    private readonly MissionStatsService _subject;

    public MissionStatsServiceTests()
    {
        _subject = new MissionStatsService(_mockSessionsContext.Object, _mockPerformanceService.Object, _mockLogger.Object);
    }

    [Fact]
    public async Task HandleMissionStartedAsync_WhenNoMatchingSession_ShouldCreateNewSession()
    {
        var startedAt = new DateTime(2025, 6, 14, 20, 0, 0, DateTimeKind.Utc);
        MissionSession added = null;
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns((MissionSession)null);
        _mockSessionsContext.Setup(x => x.Add(It.IsAny<MissionSession>())).Callback<MissionSession>(s => added = s).Returns(Task.CompletedTask);

        await _subject.HandleMissionStartedAsync("session-123", "co40_op_eagle", "Altis", "Main", startedAt);

        added.Should().NotBeNull();
        added.SessionId.Should().Be("session-123");
        added.Mission.Should().Be("co40_op_eagle");
        added.Map.Should().Be("Altis");
        added.Server.Should().Be("Main");
        added.MissionStarted.Should().Be(startedAt);
        _mockSessionsContext.Verify(x => x.Add(It.IsAny<MissionSession>()), Times.Once);
    }

    [Fact]
    public async Task HandleMissionStartedAsync_WhenSessionExists_ShouldUpdateExistingSession()
    {
        var startedAt = new DateTime(2025, 6, 14, 20, 0, 0, DateTimeKind.Utc);
        var existingSession = new MissionSession
        {
            SessionId = "session-123",
            Mission = "co40_op_eagle",
            Map = "Altis"
        };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(existingSession);

        await _subject.HandleMissionStartedAsync("session-123", "co40_op_eagle", "Altis", "Main", startedAt);

        _mockSessionsContext.Verify(x => x.Add(It.IsAny<MissionSession>()), Times.Never);
        _mockSessionsContext.Verify(x => x.Update(existingSession.Id, It.IsAny<UpdateDefinition<MissionSession>>()), Times.Once);
    }

    [Fact]
    public async Task HandleMissionEndedAsync_WhenItClaimsTheSession_ShouldCallComputeFinalFpsStats()
    {
        var sessionId = "session-123";
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(new MissionSession { SessionId = sessionId });
        _mockSessionsContext.Setup(x => x.FindAndUpdate(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<UpdateDefinition<MissionSession>>()))
                            .ReturnsAsync(true);

        await _subject.HandleMissionEndedAsync(sessionId, 300, DateTime.UtcNow);

        _mockPerformanceService.Verify(x => x.ComputeFinalFpsStatsAsync(sessionId), Times.Once);
    }

    [Fact]
    public async Task HandleMissionEndedAsync_WhenSessionNotFound_ShouldNotComputeFps()
    {
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns((MissionSession)null);

        await _subject.HandleMissionEndedAsync("nonexistent", 300, DateTime.UtcNow);

        _mockSessionsContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<MissionSession>>()), Times.Never);
        _mockPerformanceService.Verify(x => x.ComputeFinalFpsStatsAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task FinaliseKilledSessionAsync_WhenSessionNotFound_ShouldDoNothing()
    {
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns((MissionSession)null);

        await _subject.FinaliseKilledSessionAsync("nonexistent");

        _mockSessionsContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<MissionSession>>()), Times.Never);
        _mockPerformanceService.Verify(x => x.ComputeFinalFpsStatsAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task FinaliseKilledSessionAsync_WhenAlreadyEnded_ShouldDoNothing()
    {
        var session = new MissionSession { SessionId = "session-123", MissionEnded = new DateTime(2025, 6, 14, 21, 0, 0) };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);

        await _subject.FinaliseKilledSessionAsync("session-123");

        _mockSessionsContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<MissionSession>>()), Times.Never);
    }

    [Fact]
    public async Task FinaliseKilledSessionAsync_ShouldSetMissionEndedFromLastBatchReceived()
    {
        var lastBatch = new DateTime(2025, 6, 14, 20, 30, 0);
        var missionStarted = new DateTime(2025, 6, 14, 20, 0, 0);
        var session = new MissionSession
        {
            Id = "id-1",
            SessionId = "session-123",
            Mission = "co40_op_eagle",
            Map = "Altis",
            MissionStarted = missionStarted,
            LastBatchReceived = lastBatch,
            PlayerPresence = []
        };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);
        _mockSessionsContext.Setup(x => x.FindAndUpdate(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<UpdateDefinition<MissionSession>>()))
                            .Callback(() => session.MissionEnded = lastBatch)
                            .ReturnsAsync(true);

        await _subject.FinaliseKilledSessionAsync("session-123");

        _mockSessionsContext.Verify(
            x => x.FindAndUpdate(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<UpdateDefinition<MissionSession>>()),
            Times.Once
        );
        _mockPerformanceService.Verify(x => x.ComputeFinalFpsStatsAsync("session-123"), Times.Once);
    }

    [Fact]
    public async Task FinaliseKilledSessionAsync_ShouldCloseOpenPlayerPresenceEntries()
    {
        var lastBatch = new DateTime(2025, 6, 14, 20, 30, 0);
        var session = new MissionSession
        {
            Id = "id-1",
            SessionId = "session-123",
            Mission = "co40_op_eagle",
            Map = "Altis",
            MissionStarted = new DateTime(2025, 6, 14, 20, 0, 0),
            LastBatchReceived = lastBatch,
            PlayerPresence =
            [
                new PlayerPresence
                {
                    Uid = "uid-1",
                    Name = "Player1",
                    Connected = new DateTime(2025, 6, 14, 20, 0, 0),
                    Disconnected = new DateTime(2025, 6, 14, 20, 10, 0)
                },
                new PlayerPresence
                {
                    Uid = "uid-2",
                    Name = "Player2",
                    Connected = new DateTime(2025, 6, 14, 20, 5, 0),
                    Disconnected = null
                },
                new PlayerPresence
                {
                    Uid = "uid-3",
                    Name = "Player3",
                    Connected = new DateTime(2025, 6, 14, 20, 8, 0),
                    Disconnected = null
                }
            ]
        };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);
        _mockSessionsContext.Setup(x => x.FindAndUpdate(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<UpdateDefinition<MissionSession>>()))
                            .Callback(() => session.MissionEnded = lastBatch)
                            .ReturnsAsync(true);

        await _subject.FinaliseKilledSessionAsync("session-123");

        _mockSessionsContext.Verify(
            x => x.FindAndUpdate(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<UpdateDefinition<MissionSession>>()),
            Times.Once
        );
        _mockPerformanceService.Verify(x => x.ComputeFinalFpsStatsAsync("session-123"), Times.Once);
    }
}
