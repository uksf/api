using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class PerformanceServiceTests
{
    private readonly Mock<IMissionSessionsContext> _mockSessionsContext = new();
    private readonly Mock<IPlayerMissionStatsContext> _mockPlayerStatsContext = new();
    private readonly Mock<IClock> _mockClock = new();
    private readonly PerformanceService _subject;

    public PerformanceServiceTests()
    {
        _mockClock.Setup(x => x.UtcNow()).Returns(new DateTime(2026, 6, 14, 20, 30, 0, DateTimeKind.Utc));
        _subject = new PerformanceService(_mockSessionsContext.Object, _mockPlayerStatsContext.Object, _mockClock.Object);
    }

    [Fact]
    public async Task HandlePerformanceEvent_ShouldAppendServerFpsSamples()
    {
        var session = new MissionSession { SessionId = "session-1", MissionStarted = DateTime.UtcNow.AddMinutes(-5) };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);
        UpdateDefinition<MissionSession> captured = null;
        _mockSessionsContext.Setup(x => x.Update(session.Id, It.IsAny<UpdateDefinition<MissionSession>>()))
                            .Callback<string, UpdateDefinition<MissionSession>>((_, def) => captured = def)
                            .Returns(Task.CompletedTask);

        await _subject.HandlePerformanceEventAsync("session-1", [48, 49, 47], [], []);

        var json = captured.RenderUpdate().ToJson();
        json.Should().Contain(Builders<MissionSession>.Update.PushEach(x => x.ServerFps, [48, 49, 47]).RenderUpdate().ToJson());
    }

    [Fact]
    public async Task HandlePerformanceEvent_WhenSessionNotFound_ShouldDoNothing()
    {
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns((MissionSession)null);

        await _subject.HandlePerformanceEventAsync("nonexistent", [48], [], []);

        _mockSessionsContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<MissionSession>>()), Times.Never);
    }

    [Fact]
    public async Task HandlePerformanceEvent_ShouldAppendHeadlessClientSamples()
    {
        var session = new MissionSession
        {
            SessionId = "session-1",
            MissionStarted = DateTime.UtcNow.AddMinutes(-5),
            HeadlessClientPerformance = [new HeadlessClientPerformance { Name = "HC1", Fps = [45, 46] }]
        };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);
        UpdateDefinition<MissionSession> captured = null;
        _mockSessionsContext.Setup(x => x.Update(session.Id, It.IsAny<UpdateDefinition<MissionSession>>()))
                            .Callback<string, UpdateDefinition<MissionSession>>((_, def) => captured = def)
                            .Returns(Task.CompletedTask);

        var headlessClients = new List<HeadlessClientPerformance> { new() { Name = "HC1", Fps = [47, 48] } };

        await _subject.HandlePerformanceEventAsync("session-1", [50], headlessClients, []);

        var expected = Builders<MissionSession>.Update.Combine(
                                                   Builders<MissionSession>.Update.PushEach(x => x.ServerFps, [50]),
                                                   Builders<MissionSession>.Update.PushEach(x => x.HeadlessClientPerformance[0].Fps, [47, 48])
                                               )
                                               .RenderUpdate();
        captured.RenderUpdate().Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task HandlePerformanceEvent_ShouldCreateNewHeadlessClientEntry()
    {
        var session = new MissionSession
        {
            SessionId = "session-1",
            MissionStarted = DateTime.UtcNow.AddMinutes(-5),
            HeadlessClientPerformance = []
        };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);
        var captured = new List<UpdateDefinition<MissionSession>>();
        _mockSessionsContext.Setup(x => x.Update(session.Id, It.IsAny<UpdateDefinition<MissionSession>>()))
                            .Callback<string, UpdateDefinition<MissionSession>>((_, def) => captured.Add(def))
                            .Returns(Task.CompletedTask);

        var headlessClients = new List<HeadlessClientPerformance> { new() { Name = "HC1", Fps = [49, 50] } };

        await _subject.HandlePerformanceEventAsync("session-1", [50], headlessClients, []);

        captured.Should().HaveCount(2);
        captured[0]
            .RenderUpdate()
            .Should()
            .BeEquivalentTo(Builders<MissionSession>.Update.PushEach(x => x.HeadlessClientPerformance, headlessClients).RenderUpdate());
        captured[1].RenderUpdate().Should().BeEquivalentTo(Builders<MissionSession>.Update.PushEach(x => x.ServerFps, [50]).RenderUpdate());
    }

    [Fact]
    public async Task HandlePerformanceEvent_NewAndExistingPlayer_ShouldNotDoubleAppendNew()
    {
        var session = new MissionSession
        {
            SessionId = "session-1",
            MissionStarted = DateTime.UtcNow.AddMinutes(-5),
            PlayerPerformance = [new PlayerPerformance { Uid = "EXISTING", Fps = [60, 61] }]
        };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);

        var capturedUpdates = new List<BsonValue>();
        var renderArgs = new RenderArgs<MissionSession>(BsonSerializer.SerializerRegistry.GetSerializer<MissionSession>(), BsonSerializer.SerializerRegistry);
        _mockSessionsContext.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<MissionSession>>()))
                            .Callback<string, UpdateDefinition<MissionSession>>((_, def) => capturedUpdates.Add(def.Render(renderArgs)))
                            .Returns(Task.CompletedTask);

        var players = new List<PlayerPerformance> { new() { Uid = "NEW", Fps = [70, 71] }, new() { Uid = "EXISTING", Fps = [62, 63] } };

        await _subject.HandlePerformanceEventAsync("session-1", [], [], players);

        capturedUpdates.Should().HaveCount(2);

        var phaseTwoJson = capturedUpdates[1].ToJson();
        phaseTwoJson.Should().Contain("playerPerformance.0.fps");
        phaseTwoJson.Should().NotContain("playerPerformance.1.fps");
    }

    [Fact]
    public async Task HandlePerformanceEvent_ShouldExtendGapForAbsentPlayer()
    {
        var session = new MissionSession
        {
            SessionId = "session-1",
            MissionStarted = DateTime.UtcNow.AddMinutes(-5),
            PlayerPerformance = [new PlayerPerformance { Uid = "player1", Fps = [40, 45] }]
        };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);
        var captured = new List<UpdateDefinition<MissionSession>>();
        _mockSessionsContext.Setup(x => x.Update(session.Id, It.IsAny<UpdateDefinition<MissionSession>>()))
                            .Callback<string, UpdateDefinition<MissionSession>>((_, def) => captured.Add(def))
                            .Returns(Task.CompletedTask);

        await _subject.HandlePerformanceEventAsync("session-1", [50], [], []);

        captured.Should().HaveCount(2);
        var gap = captured[1].RenderUpdate().ToJson();
        gap.Should().Contain("playerPerformance").And.Contain("-5");
    }

    [Fact]
    public async Task HandlePerformanceEvent_AbsentPlayers_ShouldExtendTheirOwnRows()
    {
        var session = new MissionSession
        {
            SessionId = "session-1",
            MissionStarted = DateTime.UtcNow.AddMinutes(-5),
            PlayerPerformance =
            [
                new PlayerPerformance { Uid = "LEFT", Fps = [40, 45] },
                new PlayerPerformance { Uid = "PRESENT", Fps = [60] },
                new PlayerPerformance { Uid = "GAP", Fps = [50, -5] }
            ]
        };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);

        var capturedUpdates = new List<BsonDocument>();
        var renderArgs = new RenderArgs<MissionSession>(BsonSerializer.SerializerRegistry.GetSerializer<MissionSession>(), BsonSerializer.SerializerRegistry);
        _mockSessionsContext.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<MissionSession>>()))
                            .Callback<string, UpdateDefinition<MissionSession>>((_, def) => capturedUpdates.Add(def.Render(renderArgs).AsBsonDocument))
                            .Returns(Task.CompletedTask);

        await _subject.HandlePerformanceEventAsync("session-1", [], [], [new PlayerPerformance { Uid = "PRESENT", Fps = [61] }]);

        capturedUpdates[^1]
            .Should()
            .BeEquivalentTo(BsonDocument.Parse("{ '$push': { 'playerPerformance.0.fps': -5 }, '$set': { 'playerPerformance.2.fps.1': -10 } }"));
    }
}
