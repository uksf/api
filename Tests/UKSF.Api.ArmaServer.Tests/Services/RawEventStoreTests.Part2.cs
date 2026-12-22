using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Conventions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class RawEventStoreTests
{
    [Fact]
    public async Task StoreAsync_SamplerEventWithoutUid_IsSkipped()
    {
        var events = new List<BsonDocument> { new() { { "type", "samplerBatch" }, { "distanceOnFoot", new BsonArray(new[] { (BsonValue)1.0 }) } } };

        await _subject.StoreAsync("session-1", events);

        _samplerContext.Verify(
            x => x.Upsert(It.IsAny<Expression<Func<MissionStatsEventsSampler, bool>>>(), It.IsAny<UpdateDefinition<MissionStatsEventsSampler>>()),
            Times.Never
        );
    }

    [Fact]
    public async Task StoreAsync_CombatEvents_RetriesOnDuplicateKey_AfterConcurrentBucketInsert()
    {
        const string sessionId = "s-race";

        _combatContext
            .SetupSequence(x => x.FindFirst(
                               It.IsAny<Expression<Func<MissionStatsEventsCombat, bool>>>(),
                               It.IsAny<Expression<Func<MissionStatsEventsCombat, object>>>()
                           )
            )
            .Returns((MissionStatsEventsCombat)null)
            .Returns(
                new MissionStatsEventsCombat
                {
                    Id = "concurrent-bucket",
                    MissionSessionId = sessionId,
                    BucketIndex = 1,
                    EventCount = 100
                }
            );

        var addedBuckets = new List<MissionStatsEventsCombat>();
        var firstAddCall = true;
        _combatContext.Setup(x => x.Add(It.IsAny<MissionStatsEventsCombat>()))
                      .Returns<MissionStatsEventsCombat>(b =>
                          {
                              if (firstAddCall)
                              {
                                  firstAddCall = false;
                                  throw MakeDuplicateKeyException();
                              }

                              addedBuckets.Add(b);
                              return Task.CompletedTask;
                          }
                      );

        var events = new List<BsonDocument> { BsonDocument.Parse("{\"type\":\"shot\",\"uid\":\"u1\"}") };

        await _subject.StoreAsync(sessionId, events);

        addedBuckets.Should().HaveCount(1);
        addedBuckets[0].BucketIndex.Should().Be(2);
    }

    [Fact]
    public async Task StoreAsync_MixedBatch_RoutesEachTypeCorrectly()
    {
        _combatContext.Setup(x => x.FindFirst(
                                 It.IsAny<Expression<Func<MissionStatsEventsCombat, bool>>>(),
                                 It.IsAny<Expression<Func<MissionStatsEventsCombat, object>>>()
                             )
                      )
                      .Returns((MissionStatsEventsCombat)null);

        var events = new List<BsonDocument>
        {
            SamplerEvent("u1", [1.0]),
            new() { { "type", "shot" }, { "uid", "u1" } },
            new() { { "type", "unconscious" }, { "uid", "u1" } }
        };

        await _subject.StoreAsync("session-1", events);

        _samplerContext.Verify(
            x => x.Upsert(It.IsAny<Expression<Func<MissionStatsEventsSampler, bool>>>(), It.IsAny<UpdateDefinition<MissionStatsEventsSampler>>()),
            Times.Once
        );
        _combatContext.Verify(x => x.Add(It.IsAny<MissionStatsEventsCombat>()), Times.Once);
        _lifecycleContext.Verify(
            x => x.Upsert(It.IsAny<Expression<Func<MissionStatsEventsLifecycle, bool>>>(), It.IsAny<UpdateDefinition<MissionStatsEventsLifecycle>>()),
            Times.Once
        );
    }
}
