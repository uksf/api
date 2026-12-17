using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Models;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

public sealed class TelemetryStatisticsBuild : MongoObject
{
    public string RunId { get; set; }
    public string Fingerprint { get; set; }
    public bool Refused { get; set; }
    public List<string> Players { get; set; } = [];
    public DateTime BuiltAt { get; set; }
}

public sealed class TelemetryStatisticsStore(IMongoDatabase database, IUksfLogger logger = null)
{
    private readonly IMongoCollection<TelemetryStatisticsBuild> _builds = database.GetCollection<TelemetryStatisticsBuild>("telemetryStatisticsBuilds");
    private readonly IMongoCollection<MissionStats> _missions = database.GetCollection<MissionStats>("missionStats");
    private readonly IMongoCollection<PlayerMissionStats> _players = database.GetCollection<PlayerMissionStats>("playerMissionStats");
    private readonly IMongoCollection<TelemetryEntry> _segments = database.GetCollection<TelemetryEntry>("telemetrySegments");

    public async Task<List<string>> RunsReceivedSince(DateTime since, CancellationToken cancellationToken) =>
        await (await _segments.DistinctAsync(x => x.RunId, x => x.ReceivedAt >= since, cancellationToken: cancellationToken)).ToListAsync(cancellationToken);

    public Task<List<TelemetryEntry>> Segments(string runId, CancellationToken cancellationToken) =>
        _segments.Find(x => x.RunId == runId).SortBy(x => x.ProducerId).ThenBy(x => x.SegNo).ToListAsync(cancellationToken);

    public Task<TelemetryStatisticsBuild> Build(string runId, CancellationToken cancellationToken) =>
        _builds.Find(x => x.RunId == runId).FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> RefuseLegacy(string runId, string fingerprint, CancellationToken cancellationToken)
    {
        var existing = await Build(runId, cancellationToken);
        if (existing?.Refused == true)
        {
            if (existing.Fingerprint != fingerprint) await Remember(runId, fingerprint, true, cancellationToken);
            return true;
        }

        if (!await HasLegacyStatistics(runId, cancellationToken)) return false;
        logger?.LogWarning($"Refusing telemetry statistics for run {runId}: the legacy path already wrote statistics for this session");
        await Remember(runId, fingerprint, true, cancellationToken);
        return true;
    }

    public async Task Save(string runId, string fingerprint, TelemetryStatisticsResult result, CancellationToken cancellationToken)
    {
        if (await RefuseLegacy(runId, fingerprint, cancellationToken)) return;
        var previous = await Build(runId, cancellationToken);
        var cleared = (previous?.Players ?? []).Except(result.Players.Keys).Select(uid => new PlayerMissionStats { PlayerUid = uid });
        foreach (var stats in result.Players.Values.Concat(cleared))
        {
            await _players.UpdateOneAsync(
                x => x.MissionSessionId == runId && x.PlayerUid == stats.PlayerUid,
                PlayerFields(runId, stats),
                new UpdateOptions { IsUpsert = true },
                cancellationToken
            );
        }

        var mission = result.Mission;
        await _missions.UpdateOneAsync(
            x => x.MissionSessionId == runId,
            Builders<MissionStats>.Update.SetOnInsert(x => x.MissionSessionId, runId)
                                  .Set(x => x.VehiclesDestroyed, mission.VehiclesDestroyed)
                                  .Set(x => x.KillsByMethod, mission.KillsByMethod)
                                  .Set(x => x.CasualtiesBySide, mission.CasualtiesBySide)
                                  .Set(x => x.Gaps, mission.Gaps),
            new UpdateOptions { IsUpsert = true },
            cancellationToken
        );
        await _builds.UpdateOneAsync(
            x => x.RunId == runId,
            Builders<TelemetryStatisticsBuild>.Update.Set(x => x.Fingerprint, fingerprint)
                                              .Set(x => x.Refused, false)
                                              .Set(x => x.Players, result.Players.Keys.Order().ToList())
                                              .Set(x => x.BuiltAt, DateTime.UtcNow),
            new UpdateOptions { IsUpsert = true },
            cancellationToken
        );
    }

    private Task Remember(string runId, string fingerprint, bool refused, CancellationToken cancellationToken) =>
        _builds.UpdateOneAsync(
            x => x.RunId == runId,
            Builders<TelemetryStatisticsBuild>.Update.Set(x => x.Fingerprint, fingerprint).Set(x => x.Refused, refused).Set(x => x.BuiltAt, DateTime.UtcNow),
            new UpdateOptions { IsUpsert = true },
            cancellationToken
        );

    private async Task<bool> HasLegacyStatistics(string runId, CancellationToken cancellationToken) =>
        await database.GetCollection<MissionStatsEventsCombat>("missionStatsEventsCombat").Find(x => x.MissionSessionId == runId).AnyAsync(cancellationToken) ||
        await database.GetCollection<MissionStatsEventsSampler>("missionStatsEventsSampler")
                      .Find(x => x.MissionSessionId == runId)
                      .AnyAsync(cancellationToken) ||
        await HasGenuineLifecycle(runId, cancellationToken);

    private async Task<bool> HasGenuineLifecycle(string runId, CancellationToken cancellationToken)
    {
        var docs = await database.GetCollection<MissionStatsEventsLifecycle>("missionStatsEventsLifecycle")
                                 .Find(x => x.MissionSessionId == runId)
                                 .ToListAsync(cancellationToken);
        return docs.Any(doc => doc.Events.Any(Genuine));
    }

    private static bool Genuine(BsonDocument evt) => !evt.TryGetValue("synthetic", out var flag) || !flag.IsBoolean || !flag.AsBoolean;

    private static UpdateDefinition<PlayerMissionStats> PlayerFields(string runId, PlayerMissionStats stats) =>
        Builders<PlayerMissionStats>.Update.SetOnInsert(x => x.MissionSessionId, runId)
                                    .SetOnInsert(x => x.PlayerUid, stats.PlayerUid)
                                    .Set(x => x.TotalShots, stats.TotalShots)
                                    .Set(x => x.TotalHits, stats.TotalHits)
                                    .Set(x => x.WeaponBreakdown, stats.WeaponBreakdown)
                                    .Set(x => x.BallisticShots, stats.BallisticShots)
                                    .Set(x => x.BallisticHits, stats.BallisticHits)
                                    .Set(x => x.ExplosiveShots, stats.ExplosiveShots)
                                    .Set(x => x.ExplosiveHits, stats.ExplosiveHits)
                                    .Set(x => x.OtherShots, stats.OtherShots)
                                    .Set(x => x.OtherHits, stats.OtherHits)
                                    .Set(x => x.BodyPartHits, stats.BodyPartHits)
                                    .Set(x => x.HitsByTargetType, stats.HitsByTargetType)
                                    .Set(x => x.Kills, stats.Kills)
                                    .Set(x => x.KillsByTargetType, stats.KillsByTargetType)
                                    .Set(x => x.KillsByWeapon, stats.KillsByWeapon)
                                    .Set(x => x.KillsByWeaponType, stats.KillsByWeaponType)
                                    .Set(x => x.TotalDamageDealt, stats.TotalDamageDealt)
                                    .Set(x => x.DamageDealtByAmmo, stats.DamageDealtByAmmo)
                                    .Set(x => x.TimesWounded, stats.TimesWounded)
                                    .Set(x => x.WoundsByBodyPart, stats.WoundsByBodyPart)
                                    .Set(x => x.WoundsByDamageType, stats.WoundsByDamageType)
                                    .Set(x => x.DistanceOnFoot, stats.DistanceOnFoot)
                                    .Set(x => x.DistanceInVehicle, stats.DistanceInVehicle)
                                    .Set(x => x.TotalFuelLitres, stats.TotalFuelLitres)
                                    .Set(x => x.ExplosivesPlaced, stats.ExplosivesPlaced)
                                    .Set(x => x.TimesUnconscious, stats.TimesUnconscious)
                                    .Set(x => x.TimesInCardiacArrest, stats.TimesInCardiacArrest)
                                    .Set(x => x.TimesInComa, stats.TimesInComa);
}
