using System;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class PerformanceServiceTests
{
    [Fact]
    public async Task HandlePerformanceEvent_ShouldRefreshLastEventReceived()
    {
        var expectedTime = new DateTime(2026, 6, 14, 20, 45, 0, DateTimeKind.Utc);
        _mockClock.Setup(x => x.UtcNow()).Returns(expectedTime);
        var session = new MissionSession
        {
            Id = "id-1",
            SessionId = "session-1",
            MissionStarted = expectedTime.AddMinutes(-30)
        };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(session);

        BsonDocument captured = null;
        _mockSessionsContext.Setup(x => x.Update(session.Id, It.IsAny<UpdateDefinition<MissionSession>>()))
                            .Callback<string, UpdateDefinition<MissionSession>>((_, def) => captured = def.RenderUpdate().AsBsonDocument)
                            .Returns(Task.CompletedTask);

        await _subject.HandlePerformanceEventAsync("session-1", [], [], []);

        captured.Should().NotBeNull();
        captured["$set"]["lastBatchReceived"].ToUniversalTime().Should().Be(expectedTime);
    }
}
