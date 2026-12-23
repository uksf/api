using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Models;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

public sealed class TelemetryStatisticsBuild : MongoObject
{
    public string RunId { get; set; }
    public string Fingerprint { get; set; }
    public List<string> Players { get; set; } = [];
    public DateTime BuiltAt { get; set; }
}

public class TelemetryStatisticsStore(IMongoDatabase database)
{
    private readonly IMongoCollection<TelemetryStatisticsBuild> _builds = database.GetCollection<TelemetryStatisticsBuild>("telemetryStatisticsBuilds");
    private readonly IMongoCollection<MissionStats> _missions = database.GetCollection<MissionStats>("missionStats");
    private readonly IMongoCollection<PlayerMissionStats> _players = database.GetCollection<PlayerMissionStats>("playerMissionStats");
    private readonly IMongoCollection<TelemetryEntry> _segments = database.GetCollection<TelemetryEntry>("telemetrySegments");
    private readonly SemaphoreSlim _indexLock = new(1, 1);
    private bool _ready;

    private async Task EnsureIndexes(CancellationToken cancellationToken)
    {
        if (_ready) return;
        await _indexLock.WaitAsync(cancellationToken);
        try
        {
            if (_ready) return;
            await _builds.Indexes.CreateOneAsync(
                new CreateIndexModel<TelemetryStatisticsBuild>(
                    Builders<TelemetryStatisticsBuild>.IndexKeys.Ascending(x => x.RunId),
                    new CreateIndexOptions { Name = "ix_run_id", Unique = true }
                ),
                cancellationToken: cancellationToken
            );
            _ready = true;
        }
        finally
        {
            _indexLock.Release();
        }
    }

    public virtual async Task<List<string>> RunsReceivedSince(DateTime since, CancellationToken cancellationToken) =>
        await (await _segments.DistinctAsync(x => x.RunId, x => x.ReceivedAt >= since, cancellationToken: cancellationToken)).ToListAsync(cancellationToken);

    public virtual Task<List<TelemetryEntry>> Segments(string runId, CancellationToken cancellationToken) =>
        _segments.Find(x => x.RunId == runId).SortBy(x => x.ProducerId).ThenBy(x => x.SegNo).ToListAsync(cancellationToken);

    public virtual async Task<TelemetryStatisticsBuild> Build(string runId, CancellationToken cancellationToken)
    {
        await EnsureIndexes(cancellationToken);
        return await _builds.Find(x => x.RunId == runId).FirstOrDefaultAsync(cancellationToken);
    }

    public virtual async Task Save(string runId, string fingerprint, TelemetryStatisticsResult result, CancellationToken cancellationToken)
    {
        var previous = await Build(runId, cancellationToken);
        var cleared = (previous?.Players ?? []).Except(result.Players.Keys).Select(uid => new PlayerMissionStats { PlayerUid = uid });
        var writes = result.Players.Values.Concat(cleared)
                           .Select(stats => (WriteModel<PlayerMissionStats>)new UpdateOneModel<PlayerMissionStats>(
                                       Builders<PlayerMissionStats>.Filter.Where(x => x.MissionSessionId == runId && x.PlayerUid == stats.PlayerUid),
                                       PlayerFields(runId, stats)
                                   ) { IsUpsert = true }
                           )
                           .ToList();
        if (writes.Count > 0)
        {
            await _players.BulkWriteAsync(writes, cancellationToken: cancellationToken);
        }

        var mission = result.Mission;
        await _missions.UpdateOneAsync(
            x => x.MissionSessionId == runId,
            Builders<MissionStats>.Update.SetOnInsert(x => x.MissionSessionId, runId)
                                  .Set(x => x.VehiclesDestroyed, mission.VehiclesDestroyed)
                                  .Set(x => x.CasualtiesBySide, mission.CasualtiesBySide)
                                  .Set(x => x.TelemetryRun, mission.TelemetryRun)
                                  .Set(x => x.TelemetrySegments, mission.TelemetrySegments)
                                  .Set(x => x.Gaps, mission.Gaps),
            new UpdateOptions { IsUpsert = true },
            cancellationToken
        );
        await _builds.UpdateOneAsync(
            x => x.RunId == runId,
            Builders<TelemetryStatisticsBuild>.Update.Set(x => x.Fingerprint, fingerprint)
                                              .Set(x => x.Players, result.Players.Keys.Order().ToList())
                                              .Set(x => x.BuiltAt, DateTime.UtcNow),
            new UpdateOptions { IsUpsert = true },
            cancellationToken
        );
    }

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
                                    .Set(x => x.TimesInComa, stats.TimesInComa)
                                    .Set(x => x.FpsAverage, stats.FpsAverage)
                                    .Set(x => x.FpsP1, stats.FpsP1)
                                    .Set(x => x.FpsMin, stats.FpsMin)
                                    .Set(x => x.FpsMax, stats.FpsMax);
}
