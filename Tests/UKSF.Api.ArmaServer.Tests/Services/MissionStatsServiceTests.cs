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
    static MissionStatsServiceTests()
    {
        ConventionRegistry.Register("TestCamelCase", new ConventionPack { new CamelCaseElementNameConvention() }, _ => true);
    }

    private readonly Mock<IMissionSessionsContext> _mockSessionsContext = new();
    private readonly Mock<IRawEventStore> _mockRawEventStore = new();
    private readonly Mock<IPlayerMissionStatsContext> _mockPlayerStatsContext = new();
    private readonly Mock<IMissionStatsContext> _mockMissionStatsContext = new();
    private readonly Mock<IPerformanceService> _mockPerformanceService = new();
    private readonly Mock<IUksfLogger> _mockLogger = new();

    private readonly MissionStatsService _subject;

    public MissionStatsServiceTests()
    {
        _subject = new MissionStatsService(
            _mockSessionsContext.Object,
            _mockRawEventStore.Object,
            _mockPlayerStatsContext.Object,
            _mockMissionStatsContext.Object,
            _mockPerformanceService.Object,
            _mockLogger.Object
        );
    }

    [Fact]
    public async Task GetOrCreateSessionAsync_WhenNoMatchingSession_ShouldCreateNewSession()
    {
        var receivedAt = new DateTime(2025, 6, 14, 20, 0, 0);
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns((MissionSession)null);

        var result = await _subject.GetOrCreateSessionAsync("session-123", "co40_op_eagle", "Altis", receivedAt);

        result.SessionId.Should().Be("session-123");
        result.Mission.Should().Be("co40_op_eagle");
        result.Map.Should().Be("Altis");
        result.FirstBatchReceived.Should().Be(receivedAt);
        result.LastBatchReceived.Should().Be(receivedAt);
        result.TotalBatchesReceived.Should().Be(1);
        _mockSessionsContext.Verify(x => x.Add(It.IsAny<MissionSession>()), Times.Once);
    }

    [Fact]
    public async Task GetOrCreateSessionAsync_WhenSessionExists_ShouldReturnExistingAndUpdate()
    {
        var now = new DateTime(2025, 6, 14, 20, 0, 0);
        var existingSession = new MissionSession
        {
            SessionId = "session-123",
            Mission = "co40_op_eagle",
            Map = "Altis",
            LastBatchReceived = now.AddHours(-1),
            TotalBatchesReceived = 3
        };
        _mockSessionsContext.Setup(x => x.FindFirst(It.IsAny<Expression<Func<MissionSession, bool>>>(), It.IsAny<Expression<Func<MissionSession, object>>>()))
                            .Returns(existingSession);

        var result = await _subject.GetOrCreateSessionAsync("session-123", "co40_op_eagle", "Altis", now);

        result.Id.Should().Be(existingSession.Id);
        result.TotalBatchesReceived.Should().Be(4);
        result.LastBatchReceived.Should().Be(now);
        _mockSessionsContext.Verify(x => x.Add(It.IsAny<MissionSession>()), Times.Never);
        _mockSessionsContext.Verify(x => x.Update(existingSession.Id, It.IsAny<UpdateDefinition<MissionSession>>()), Times.Once);
    }

    [Fact]
    public async Task UpdatePlayerStatsAsync_ShouldUseAtomicUpsertWithSetOnInsertIdentifiers()
    {
        var sessionId = "session-123";
        var playerUid = "76561198012345678";

        var updates = new PlayerMissionStats
        {
            TotalShots = 10,
            TotalHits = 5,
            DistanceOnFoot = 1000.5
        };

        UpdateDefinition<PlayerMissionStats> capturedUpdate = null;
        _mockPlayerStatsContext.Setup(x => x.Upsert(It.IsAny<Expression<Func<PlayerMissionStats, bool>>>(), It.IsAny<UpdateDefinition<PlayerMissionStats>>()))
                               .Callback<Expression<Func<PlayerMissionStats, bool>>, UpdateDefinition<PlayerMissionStats>>((_, u) => capturedUpdate = u)
                               .Returns(Task.CompletedTask);

        await _subject.UpdatePlayerStatsAsync(sessionId, playerUid, updates);

        _mockPlayerStatsContext.Verify(
            x => x.Upsert(It.IsAny<Expression<Func<PlayerMissionStats, bool>>>(), It.IsAny<UpdateDefinition<PlayerMissionStats>>()),
            Times.Once
        );
        _mockPlayerStatsContext.Verify(x => x.Add(It.IsAny<PlayerMissionStats>()), Times.Never);
        _mockPlayerStatsContext.Verify(
            x => x.Update(It.IsAny<Expression<Func<PlayerMissionStats, bool>>>(), It.IsAny<UpdateDefinition<PlayerMissionStats>>()),
            Times.Never
        );

        capturedUpdate.Should().NotBeNull();
        var serializer = MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry.GetSerializer<PlayerMissionStats>();
        var rendered = capturedUpdate.Render(
            new MongoDB.Driver.RenderArgs<PlayerMissionStats>(serializer, MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry)
        );

        var setOnInsert = rendered["$setOnInsert"].AsBsonDocument;
        setOnInsert["missionSessionId"].AsString.Should().Be(sessionId);
        setOnInsert["playerUid"].AsString.Should().Be(playerUid);

        var incDoc = rendered["$inc"].AsBsonDocument;
        incDoc["totalShots"].AsInt32.Should().Be(10);
        incDoc["totalHits"].AsInt32.Should().Be(5);
        incDoc["distanceOnFoot"].AsDouble.Should().BeApproximately(1000.5, 0.01);
    }

    [Fact]
    public async Task UpdatePlayerStatsAsync_WithWeaponBreakdown_ShouldUseAtomicUpsert()
    {
        var sessionId = "session-123";
        var playerUid = "76561198012345678";
        var existing = new PlayerMissionStats
        {
            MissionSessionId = sessionId,
            PlayerUid = playerUid,
            WeaponBreakdown = new Dictionary<string, WeaponStats>
            {
                ["rhs_weap_m4a1"] = new()
                {
                    Shots = 5,
                    Hits = 2,
                    AmmoBreakdown = new Dictionary<string, AmmoStats>
                        {
                            ["rhs_ammo_556x45_M855A1"] = new() { Shots = 3 }, ["rhs_ammo_556x45_M856"] = new() { Shots = 2 }
                        }
                }
            }
        };
        _mockPlayerStatsContext.Setup(x => x.GetSingle(It.IsAny<Func<PlayerMissionStats, bool>>())).Returns(existing);

        var updates = new PlayerMissionStats
        {
            WeaponBreakdown = new Dictionary<string, WeaponStats>
            {
                ["rhs_weap_m4a1"] = new()
                {
                    Shots = 3,
                    Hits = 1,
                    AmmoBreakdown = new Dictionary<string, AmmoStats>
                        {
                            ["rhs_ammo_556x45_M855A1"] = new() { Shots = 1 }, ["rhs_ammo_556x45_M862"] = new() { Shots = 2 }
                        }
                },
                ["rhs_weap_m249"] = new()
                {
                    Shots = 10,
                    Hits = 4,
                    AmmoBreakdown = new Dictionary<string, AmmoStats> { ["rhs_ammo_762x51_M80"] = new() { Shots = 10 } }
                }
            }
        };

        await _subject.UpdatePlayerStatsAsync(sessionId, playerUid, updates);

        _mockPlayerStatsContext.Verify(
            x => x.Upsert(It.IsAny<Expression<Func<PlayerMissionStats, bool>>>(), It.IsAny<UpdateDefinition<PlayerMissionStats>>()),
            Times.Once
        );
    }

    [Fact]
    public async Task UpdatePlayerStatsAsync_WithKillsByTargetType_ShouldRenderNestedIncrementPaths()
    {
        var sessionId = "session-123";
        var playerUid = "76561198012345678";
        var existing = new PlayerMissionStats { MissionSessionId = sessionId, PlayerUid = playerUid };
        _mockPlayerStatsContext.Setup(x => x.GetSingle(It.IsAny<Func<PlayerMissionStats, bool>>())).Returns(existing);

        var updates = new PlayerMissionStats
        {
            KillsByTargetType = new Dictionary<string, KillTargetTypeStats>
            {
                ["infantry"] = new() { Count = 3, Types = new Dictionary<string, int> { ["O_Soldier_F"] = 2, ["O_Officer_F"] = 1 } },
                ["vehicle"] = new() { Count = 1, Types = new Dictionary<string, int> { ["O_MRAP_02_F"] = 1 } }
            }
        };

        UpdateDefinition<PlayerMissionStats> capturedUpdate = null;
        _mockPlayerStatsContext.Setup(x => x.Upsert(It.IsAny<Expression<Func<PlayerMissionStats, bool>>>(), It.IsAny<UpdateDefinition<PlayerMissionStats>>()))
                               .Callback<Expression<Func<PlayerMissionStats, bool>>, UpdateDefinition<PlayerMissionStats>>((_, u) => capturedUpdate = u)
                               .Returns(Task.CompletedTask);

        await _subject.UpdatePlayerStatsAsync(sessionId, playerUid, updates);

        capturedUpdate.Should().NotBeNull();

        var serializer = MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry.GetSerializer<PlayerMissionStats>();
        var rendered = capturedUpdate.Render(
            new MongoDB.Driver.RenderArgs<PlayerMissionStats>(serializer, MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry)
        );
        var incDoc = rendered["$inc"].AsBsonDocument;

        incDoc.Contains("killsByTargetType.infantry.count").Should().BeTrue();
        incDoc["killsByTargetType.infantry.count"].AsInt32.Should().Be(3);

        incDoc.Contains("killsByTargetType.infantry.types.O_Soldier_F").Should().BeTrue();
        incDoc["killsByTargetType.infantry.types.O_Soldier_F"].AsInt32.Should().Be(2);

        incDoc.Contains("killsByTargetType.infantry.types.O_Officer_F").Should().BeTrue();
        incDoc["killsByTargetType.infantry.types.O_Officer_F"].AsInt32.Should().Be(1);

        incDoc.Contains("killsByTargetType.vehicle.count").Should().BeTrue();
        incDoc["killsByTargetType.vehicle.count"].AsInt32.Should().Be(1);

        incDoc.Contains("killsByTargetType.vehicle.types.O_MRAP_02_F").Should().BeTrue();
        incDoc["killsByTargetType.vehicle.types.O_MRAP_02_F"].AsInt32.Should().Be(1);
    }

    [Fact]
    public async Task UpdatePlayerStatsAsync_WithKillsByWeapon_ShouldRenderNestedIncrementPaths()
    {
        var sessionId = "session-123";
        var playerUid = "76561198012345678";
        var existing = new PlayerMissionStats { MissionSessionId = sessionId, PlayerUid = playerUid };
        _mockPlayerStatsContext.Setup(x => x.GetSingle(It.IsAny<Func<PlayerMissionStats, bool>>())).Returns(existing);

        var updates = new PlayerMissionStats
        {
            KillsByWeapon = new Dictionary<string, KillWeaponStats>
            {
                ["rhs_weap_m4a1"] = new()
                {
                    Count = 3, Ammo = new Dictionary<string, int> { ["rhs_ammo_556x45_M855A1"] = 2, ["rhs_ammo_556x45_M856"] = 1 }
                }
            }
        };

        UpdateDefinition<PlayerMissionStats> capturedUpdate = null;
        _mockPlayerStatsContext.Setup(x => x.Upsert(It.IsAny<Expression<Func<PlayerMissionStats, bool>>>(), It.IsAny<UpdateDefinition<PlayerMissionStats>>()))
                               .Callback<Expression<Func<PlayerMissionStats, bool>>, UpdateDefinition<PlayerMissionStats>>((_, u) => capturedUpdate = u)
                               .Returns(Task.CompletedTask);

        await _subject.UpdatePlayerStatsAsync(sessionId, playerUid, updates);

        var serializer = MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry.GetSerializer<PlayerMissionStats>();
        var rendered = capturedUpdate.Render(
            new MongoDB.Driver.RenderArgs<PlayerMissionStats>(serializer, MongoDB.Bson.Serialization.BsonSerializer.SerializerRegistry)
        );
        var incDoc = rendered["$inc"].AsBsonDocument;

        incDoc["killsByWeapon.rhs_weap_m4a1.count"].AsInt32.Should().Be(3);
        incDoc["killsByWeapon.rhs_weap_m4a1.ammo.rhs_ammo_556x45_M855A1"].AsInt32.Should().Be(2);
        incDoc["killsByWeapon.rhs_weap_m4a1.ammo.rhs_ammo_556x45_M856"].AsInt32.Should().Be(1);
    }
}
