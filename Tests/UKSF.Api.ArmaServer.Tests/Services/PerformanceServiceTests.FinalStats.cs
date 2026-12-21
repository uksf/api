using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class PerformanceServiceTests
{
    [Fact]
    public async Task ComputeFinalFpsStats_ShouldComputeP1AndAverageFromData()
    {
        var fpsSamples = Enumerable.Range(1, 100).Select(i => i).ToList();
        var session = new MissionSession { SessionId = "session-1", PlayerPerformance = [new PlayerPerformance { Uid = "player1", Fps = fpsSamples }] };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);

        var expectedUpdate = Builders<PlayerMissionStats>.Update.SetOnInsert(x => x.MissionSessionId, "session-1")
                                                         .SetOnInsert(x => x.PlayerUid, "player1")
                                                         .Set(x => x.FpsP1, 1)
                                                         .Set(x => x.FpsAverage, 50.5)
                                                         .Min(x => x.FpsMin, 1)
                                                         .Max(x => x.FpsMax, 100)
                                                         .RenderUpdate();

        UpdateDefinition<PlayerMissionStats> capturedUpdate = null;
        _mockPlayerStatsContext.Setup(x => x.Upsert(It.IsAny<Expression<Func<PlayerMissionStats, bool>>>(), It.IsAny<UpdateDefinition<PlayerMissionStats>>()))
                               .Callback((Expression<Func<PlayerMissionStats, bool>> _, UpdateDefinition<PlayerMissionStats> update) => capturedUpdate = update)
                               .Returns(Task.CompletedTask);

        await _subject.ComputeFinalFpsStatsAsync("session-1");

        capturedUpdate.Should().NotBeNull();
        capturedUpdate.RenderUpdate().Should().BeEquivalentTo(expectedUpdate);
    }

    [Fact]
    public async Task ComputeFinalFpsStats_ShouldSkipGapValues()
    {
        var fps = new List<int>
        {
            40,
            45,
            -10,
            50,
            55
        };
        var session = new MissionSession { SessionId = "session-1", PlayerPerformance = [new PlayerPerformance { Uid = "player1", Fps = fps }] };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);

        var expectedUpdate = Builders<PlayerMissionStats>.Update.SetOnInsert(x => x.MissionSessionId, "session-1")
                                                         .SetOnInsert(x => x.PlayerUid, "player1")
                                                         .Set(x => x.FpsP1, 40)
                                                         .Set(x => x.FpsAverage, 47.5)
                                                         .Min(x => x.FpsMin, 40)
                                                         .Max(x => x.FpsMax, 55)
                                                         .RenderUpdate();

        UpdateDefinition<PlayerMissionStats> capturedUpdate = null;
        _mockPlayerStatsContext.Setup(x => x.Upsert(It.IsAny<Expression<Func<PlayerMissionStats, bool>>>(), It.IsAny<UpdateDefinition<PlayerMissionStats>>()))
                               .Callback((Expression<Func<PlayerMissionStats, bool>> _, UpdateDefinition<PlayerMissionStats> update) => capturedUpdate = update)
                               .Returns(Task.CompletedTask);

        await _subject.ComputeFinalFpsStatsAsync("session-1");

        capturedUpdate.Should().NotBeNull();
        capturedUpdate.RenderUpdate().Should().BeEquivalentTo(expectedUpdate);
    }

    [Fact]
    public async Task ComputeFinalFpsStatsAsync_ComputesAverageFromSessionFpsSamples_NotFromRollingTotals()
    {
        var fps = new List<int>
        {
            40,
            50,
            60
        };
        var session = new MissionSession { SessionId = "session-1", PlayerPerformance = [new PlayerPerformance { Uid = "player1", Fps = fps }] };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);

        var expectedUpdate = Builders<PlayerMissionStats>.Update.SetOnInsert(x => x.MissionSessionId, "session-1")
                                                         .SetOnInsert(x => x.PlayerUid, "player1")
                                                         .Set(x => x.FpsP1, 40)
                                                         .Set(x => x.FpsAverage, 50.0)
                                                         .Min(x => x.FpsMin, 40)
                                                         .Max(x => x.FpsMax, 60)
                                                         .RenderUpdate();

        UpdateDefinition<PlayerMissionStats> capturedUpdate = null;
        _mockPlayerStatsContext.Setup(x => x.Upsert(It.IsAny<Expression<Func<PlayerMissionStats, bool>>>(), It.IsAny<UpdateDefinition<PlayerMissionStats>>()))
                               .Callback((Expression<Func<PlayerMissionStats, bool>> _, UpdateDefinition<PlayerMissionStats> update) => capturedUpdate = update)
                               .Returns(Task.CompletedTask);

        await _subject.ComputeFinalFpsStatsAsync("session-1");

        capturedUpdate.Should().NotBeNull();
        capturedUpdate.RenderUpdate().Should().BeEquivalentTo(expectedUpdate);
    }

    [Fact]
    public async Task ComputeFinalFpsStatsAsync_UsesUpsert_NotCheckThenInsert()
    {
        var fps = new List<int>
        {
            40,
            45,
            50,
            55
        };
        var session = new MissionSession { SessionId = "session-1", PlayerPerformance = [new PlayerPerformance { Uid = "player1", Fps = fps }] };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);

        await _subject.ComputeFinalFpsStatsAsync("session-1");

        _mockPlayerStatsContext.Verify(
            x => x.Upsert(It.IsAny<Expression<Func<PlayerMissionStats, bool>>>(), It.IsAny<UpdateDefinition<PlayerMissionStats>>()),
            Times.Once
        );
        _mockPlayerStatsContext.Verify(x => x.GetSingle(It.IsAny<Func<PlayerMissionStats, bool>>()), Times.Never);
        _mockPlayerStatsContext.Verify(x => x.Add(It.IsAny<PlayerMissionStats>()), Times.Never);
        _mockPlayerStatsContext.Verify(
            x => x.Update(It.IsAny<Expression<Func<PlayerMissionStats, bool>>>(), It.IsAny<UpdateDefinition<PlayerMissionStats>>()),
            Times.Never
        );
    }
}
