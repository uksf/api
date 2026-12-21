using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MassTransit;
using MongoDB.Bson;
using Moq;
using UKSF.Api.ArmaServer.Consumers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Services.StatsEventProcessors;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Consumers;

public partial class ProcessMissionStatsBatchConsumerTests
{
    [Fact]
    public async Task Consume_BatchEnqueuedAfterMissionEnded_IsRejectedAndNothingWritten()
    {
        var sessionId = "s-late";
        var missionEnded = new DateTime(2026, 4, 25, 20, 56, 0, DateTimeKind.Utc);
        var enqueueAt = missionEnded.AddSeconds(15);

        _missionStatsService.Setup(x => x.GetOrCreateSessionAsync(sessionId, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>()))
                            .ReturnsAsync(new MissionSession { SessionId = sessionId, MissionEnded = missionEnded });

        var batch = new ProcessMissionStatsBatch
        {
            SessionId = sessionId,
            Mission = "m",
            Map = "k",
            ReceivedAt = enqueueAt.AddSeconds(2),
            EnqueueAt = enqueueAt,
            Events = ["{\"type\":\"shot\",\"uid\":\"u1\"}"]
        };

        var context = CreateContext(batch);

        await _consumer.Consume(context.Object);

        _rawEventStore.Verify(x => x.StoreAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()), Times.Never);
        _missionStatsService.Verify(x => x.UpdatePlayerStatsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PlayerMissionStats>()), Times.Never);
    }

    [Fact]
    public async Task Consume_BatchWithDefaultEnqueueAt_IsNotRejectedWhenMissionEnded()
    {
        var sessionId = "s-okay";
        _missionStatsService.Setup(x => x.GetOrCreateSessionAsync(sessionId, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>()))
                            .ReturnsAsync(new MissionSession { SessionId = sessionId, MissionEnded = new DateTime(2026, 4, 25, 20, 56, 0, DateTimeKind.Utc) });

        var batch = new ProcessMissionStatsBatch
        {
            SessionId = sessionId,
            Mission = "m",
            Map = "k",
            ReceivedAt = DateTime.UtcNow,
            Events = ["{\"type\":\"shot\",\"uid\":\"u1\"}"]
        };

        var context = CreateContext(batch);

        await _consumer.Consume(context.Object);

        _rawEventStore.Verify(x => x.StoreAsync(sessionId, It.IsAny<List<BsonDocument>>()), Times.Once);
    }

    [Fact]
    public async Task Consume_KillEventWithAssistsArray_IgnoresAssistsField()
    {
        var batch = new ProcessMissionStatsBatch
        {
            SessionId = "s",
            Mission = "m",
            Map = "k",
            ReceivedAt = DateTime.UtcNow,
            Events =
            [
                "{\"type\":\"kill\",\"killerUid\":\"k1\",\"indirect\":false,\"targetType\":\"infantry\"," +
                "\"targetClassname\":\"O_Soldier_F\",\"weapon\":\"\",\"ammo\":\"\"," +
                "\"assists\":[{\"uid\":\"a1\",\"totalDamage\":15.5}]}"
            ]
        };

        var statsByUid = new Dictionary<string, PlayerMissionStats>();
        _missionStatsService.Setup(x => x.UpdatePlayerStatsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PlayerMissionStats>()))
                            .Callback<string, string, PlayerMissionStats>((_, uid, stats) => statsByUid[uid] = stats)
                            .Returns(Task.CompletedTask);

        var context = CreateContext(batch);

        await _consumer.Consume(context.Object);

        statsByUid.Should().ContainKey("k1");
        statsByUid.Should().NotContainKey("a1");
    }
}
