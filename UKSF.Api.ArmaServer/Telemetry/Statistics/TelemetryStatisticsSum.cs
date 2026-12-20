using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal static class TelemetryStatisticsSum
{
    public static TelemetryStatisticsResult Sum(IReadOnlyList<TelemetryStatisticsResult> runs)
    {
        var players = new Dictionary<string, PlayerMissionStats>();
        var mission = new MissionStats();
        foreach (var run in runs)
        {
            foreach (var (uid, stats) in run.Players)
            {
                if (!players.TryGetValue(uid, out var total)) players[uid] = total = new PlayerMissionStats { PlayerUid = uid };
                Add(total, stats);
            }

            mission.VehiclesDestroyed += run.Mission.VehiclesDestroyed;
            foreach (var (side, casualties) in run.Mission.CasualtiesBySide)
            {
                var sum = TelemetryStatistics.Casualties(mission, side);
                sum.Killed += casualties.Killed;
                sum.Wounded += casualties.Wounded;
                sum.Unconscious += casualties.Unconscious;
            }

            mission.Gaps.AddRange(run.Mission.Gaps);
        }

        TelemetryStatistics.NormalizeMinDistances(players.Values);
        return new TelemetryStatisticsResult(players, mission);
    }

    private static void Add(PlayerMissionStats total, PlayerMissionStats stats)
    {
        total.TotalShots += stats.TotalShots;
        total.TotalHits += stats.TotalHits;
        total.BallisticShots += stats.BallisticShots;
        total.BallisticHits += stats.BallisticHits;
        total.ExplosiveShots += stats.ExplosiveShots;
        total.ExplosiveHits += stats.ExplosiveHits;
        total.OtherShots += stats.OtherShots;
        total.OtherHits += stats.OtherHits;
        total.TotalDamageDealt += stats.TotalDamageDealt;
        total.TimesWounded += stats.TimesWounded;
        total.DistanceOnFoot += stats.DistanceOnFoot;
        total.DistanceInVehicle += stats.DistanceInVehicle;
        total.TotalFuelLitres += stats.TotalFuelLitres;
        total.ExplosivesPlaced += stats.ExplosivesPlaced;
        total.TimesUnconscious += stats.TimesUnconscious;
        total.TimesInCardiacArrest += stats.TimesInCardiacArrest;
        total.TimesInComa += stats.TimesInComa;
        total.Kills.Direct += stats.Kills.Direct;
        total.Kills.Indirect += stats.Kills.Indirect;
        total.Kills.AsVehicleCrew += stats.Kills.AsVehicleCrew;
        total.Kills.AsUavOperator += stats.Kills.AsUavOperator;
        total.Kills.FriendlyFire += stats.Kills.FriendlyFire;
        total.Kills.Civilians += stats.Kills.Civilians;
        total.Kills.Captives += stats.Kills.Captives;
        total.Kills.Collisions += stats.Kills.Collisions;
        AddCounts(total.BodyPartHits, stats.BodyPartHits);
        AddCounts(total.HitsByTargetType, stats.HitsByTargetType);
        AddCounts(total.KillsByWeaponType, stats.KillsByWeaponType);
        AddCounts(total.WoundsByBodyPart, stats.WoundsByBodyPart);
        AddCounts(total.WoundsByDamageType, stats.WoundsByDamageType);
        foreach (var (ammo, damage) in stats.DamageDealtByAmmo) total.DamageDealtByAmmo[ammo] = total.DamageDealtByAmmo.GetValueOrDefault(ammo) + damage;
        foreach (var (type, kills) in stats.KillsByTargetType)
        {
            if (!total.KillsByTargetType.TryGetValue(type, out var bucket)) total.KillsByTargetType[type] = bucket = new KillTargetTypeStats();
            bucket.Count += kills.Count;
            AddCounts(bucket.Types, kills.Types);
        }

        foreach (var (weapon, kills) in stats.KillsByWeapon)
        {
            if (!total.KillsByWeapon.TryGetValue(weapon, out var bucket)) total.KillsByWeapon[weapon] = bucket = new KillWeaponStats();
            bucket.Count += kills.Count;
            AddCounts(bucket.Ammo, kills.Ammo);
        }

        foreach (var (weapon, weaponStats) in stats.WeaponBreakdown)
        {
            if (!total.WeaponBreakdown.TryGetValue(weapon, out var sum)) total.WeaponBreakdown[weapon] = sum = new WeaponStats();
            sum.Shots += weaponStats.Shots;
            sum.Hits += weaponStats.Hits;
            sum.EngagementDistanceSum += weaponStats.EngagementDistanceSum;
            if (weaponStats.Hits > 0) sum.MinEngagementDistance = Math.Min(sum.MinEngagementDistance, weaponStats.MinEngagementDistance);
            sum.MaxEngagementDistance = Math.Max(sum.MaxEngagementDistance, weaponStats.MaxEngagementDistance);
            foreach (var (ammo, ammoStats) in weaponStats.AmmoBreakdown)
            {
                if (!sum.AmmoBreakdown.TryGetValue(ammo, out var ammoSum)) sum.AmmoBreakdown[ammo] = ammoSum = new AmmoStats();
                ammoSum.Shots += ammoStats.Shots;
                ammoSum.Hits += ammoStats.Hits;
                ammoSum.EngagementDistanceSum += ammoStats.EngagementDistanceSum;
                if (ammoStats.Hits > 0) ammoSum.MinEngagementDistance = Math.Min(ammoSum.MinEngagementDistance, ammoStats.MinEngagementDistance);
                ammoSum.MaxEngagementDistance = Math.Max(ammoSum.MaxEngagementDistance, ammoStats.MaxEngagementDistance);
                AddCounts(ammoSum.BodyPartHits, ammoStats.BodyPartHits);
            }
        }
    }

    private static void AddCounts(Dictionary<string, int> total, Dictionary<string, int> counts)
    {
        foreach (var (key, count) in counts) total[key] = total.GetValueOrDefault(key) + count;
    }
}
