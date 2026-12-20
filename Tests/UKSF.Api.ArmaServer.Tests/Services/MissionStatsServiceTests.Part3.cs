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
    public async Task FinaliseKilledSessionAsync_ShouldComputeFps()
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

        await _subject.FinaliseKilledSessionAsync("session-123");

        _mockRawEventStore.Verify(x => x.StoreAsync("session-123", It.IsAny<List<BsonDocument>>()), Times.Once);
        _mockPerformanceService.Verify(x => x.ComputeFinalFpsStatsAsync("session-123"), Times.Once);
    }
}
