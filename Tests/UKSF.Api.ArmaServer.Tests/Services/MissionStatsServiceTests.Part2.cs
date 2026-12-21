using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Conventions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class MissionStatsServiceTests
{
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
    public async Task HandleMissionEndedAsync_WhenSessionNotFound_ShouldDoNothing()
    {
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns((MissionSession)null);

        await _subject.HandleMissionEndedAsync("nonexistent", 300, DateTime.UtcNow);

        _mockSessionsContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<MissionSession>>()), Times.Never);
        _mockPerformanceService.Verify(x => x.ComputeFinalFpsStatsAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task UpdateMissionStatsAsync_ShouldUseAtomicUpsertWithSetOnInsertSessionId()
    {
        var sessionId = "session-123";
        var updates = new MissionStats { VehiclesDestroyed = 3 };

        UpdateDefinition<MissionStats> capturedUpdate = null;
        _mockMissionStatsContext.Setup(x => x.Upsert(It.IsAny<Expression<Func<MissionStats, bool>>>(), It.IsAny<UpdateDefinition<MissionStats>>()))
                                .Callback<Expression<Func<MissionStats, bool>>, UpdateDefinition<MissionStats>>((_, u) => capturedUpdate = u)
                                .Returns(Task.CompletedTask);

        await _subject.UpdateMissionStatsAsync(sessionId, updates);

        _mockMissionStatsContext.Verify(
            x => x.Upsert(It.IsAny<Expression<Func<MissionStats, bool>>>(), It.IsAny<UpdateDefinition<MissionStats>>()),
            Times.Once
        );
        _mockMissionStatsContext.Verify(x => x.Add(It.IsAny<MissionStats>()), Times.Never);
        _mockMissionStatsContext.Verify(
            x => x.Update(It.IsAny<Expression<Func<MissionStats, bool>>>(), It.IsAny<UpdateDefinition<MissionStats>>()),
            Times.Never
        );

        capturedUpdate.Should().NotBeNull();
        var serializer = MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry.GetSerializer<MissionStats>();
        var rendered = capturedUpdate.Render(
            new MongoDB.Driver.RenderArgs<MissionStats>(serializer, MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry)
        );

        rendered["$setOnInsert"].AsBsonDocument["missionSessionId"].AsString.Should().Be(sessionId);
        var incDoc = rendered["$inc"].AsBsonDocument;
        incDoc["vehiclesDestroyed"].AsInt32.Should().Be(3);
    }

    [Fact]
    public async Task UpdateMissionStatsAsync_WhenNoIncrements_ShouldBeNoOp()
    {
        await _subject.UpdateMissionStatsAsync("session-123", new MissionStats());

        _mockMissionStatsContext.Verify(
            x => x.Upsert(It.IsAny<Expression<Func<MissionStats, bool>>>(), It.IsAny<UpdateDefinition<MissionStats>>()),
            Times.Never
        );
    }

    [Fact]
    public async Task FinaliseKilledSessionAsync_WhenSessionNotFound_ShouldDoNothing()
    {
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns((MissionSession)null);

        await _subject.FinaliseKilledSessionAsync("nonexistent");

        _mockSessionsContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<MissionSession>>()), Times.Never);
        _mockRawEventStore.Verify(x => x.StoreAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()), Times.Never);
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
        _mockMissionStatsContext.Setup(x => x.GetSingle(It.IsAny<Func<MissionStats, bool>>())).Returns((MissionStats)null);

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
        _mockMissionStatsContext.Setup(x => x.GetSingle(It.IsAny<Func<MissionStats, bool>>())).Returns((MissionStats)null);

        await _subject.FinaliseKilledSessionAsync("session-123");

        _mockSessionsContext.Verify(
            x => x.FindAndUpdate(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<UpdateDefinition<MissionSession>>()),
            Times.Once
        );
    }

    [Fact]
    public async Task FinaliseKilledSessionAsync_ShouldBackfillSyntheticEvents()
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
                    Disconnected = null
                },
                new PlayerPresence
                {
                    Uid = "uid-2",
                    Name = "Player2",
                    Connected = new DateTime(2025, 6, 14, 20, 5, 0),
                    Disconnected = null
                }
            ]
        };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);
        _mockSessionsContext.Setup(x => x.FindAndUpdate(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<UpdateDefinition<MissionSession>>()))
                            .Callback(() => session.MissionEnded = lastBatch)
                            .ReturnsAsync(true);
        _mockMissionStatsContext.Setup(x => x.GetSingle(It.IsAny<Func<MissionStats, bool>>())).Returns((MissionStats)null);

        List<BsonDocument> capturedEvents = null;
        _mockRawEventStore.Setup(x => x.StoreAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()))
                          .Callback<string, List<BsonDocument>>((_, e) => capturedEvents = e)
                          .Returns(Task.CompletedTask);

        await _subject.FinaliseKilledSessionAsync("session-123");

        _mockRawEventStore.Verify(x => x.StoreAsync("session-123", It.IsAny<List<BsonDocument>>()), Times.Once);
        capturedEvents.Should().NotBeNull();
        capturedEvents.Should().HaveCount(3);
        capturedEvents[0].GetValue("type").AsString.Should().Be("mission_ended");
        capturedEvents.Skip(1).All(e => e.GetValue("type").AsString == "player_disconnected").Should().BeTrue();

        _mockMissionStatsContext.Verify(
            x => x.Upsert(It.IsAny<Expression<Func<MissionStats, bool>>>(), It.IsAny<UpdateDefinition<MissionStats>>()),
            Times.Never
        );
    }

    [Fact]
    public async Task FinaliseKilledSessionAsync_WhenNoOpenPresence_ShouldStillBackfillMissionEndedEvent()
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
            PlayerPresence = []
        };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);
        _mockSessionsContext.Setup(x => x.FindAndUpdate(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<UpdateDefinition<MissionSession>>()))
                            .Callback(() => session.MissionEnded = lastBatch)
                            .ReturnsAsync(true);
        _mockMissionStatsContext.Setup(x => x.GetSingle(It.IsAny<Func<MissionStats, bool>>())).Returns((MissionStats)null);

        List<BsonDocument> capturedEvents = null;
        _mockRawEventStore.Setup(x => x.StoreAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()))
                          .Callback<string, List<BsonDocument>>((_, e) => capturedEvents = e)
                          .Returns(Task.CompletedTask);

        await _subject.FinaliseKilledSessionAsync("session-123");

        _mockRawEventStore.Verify(x => x.StoreAsync("session-123", It.IsAny<List<BsonDocument>>()), Times.Once);
        capturedEvents.Should().NotBeNull();
        capturedEvents.Should().HaveCount(1);
        capturedEvents[0].GetValue("type").AsString.Should().Be("mission_ended");

        _mockMissionStatsContext.Verify(
            x => x.Upsert(It.IsAny<Expression<Func<MissionStats, bool>>>(), It.IsAny<UpdateDefinition<MissionStats>>()),
            Times.Never
        );
    }
}
