using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

public sealed record TelemetryStatisticsResult(Dictionary<string, PlayerMissionStats> Players, MissionStats Mission);

public sealed class TelemetryStatistics
{
    private static readonly string[] BallisticSimulations = ["shotBullet", "shotSpread"];

    internal static readonly string[] ExplosiveSimulations =
    [
        "shotShell", "shotMissile", "shotRocket", "shotGrenade", "shotSubmunitions", "shotMine", "shotBoundingMine", "shotDirectionalBomb", "shotTimeBomb"
    ];

    private readonly Dictionary<string, PlayerMissionStats> _players = [];
    private HashSet<int> _keptHits = [];
    private readonly MissionStats _mission = new();

    private readonly IReadOnlyList<(int Producer, int SegNo)> _coverage;

    private TelemetryStatistics(TelemetryRun run, IReadOnlyList<(int Producer, int SegNo)> coverage)
    {
        Run = run;
        _coverage = coverage;
    }

    internal TelemetryRun Run { get; }

    public static TelemetryStatisticsResult Build(IEnumerable<IEnumerable<TelemetryRow>> runs)
    {
        var builders = runs.Select(BuildOne).ToList();
        return builders.Count == 1 ? builders[0] : TelemetryStatisticsSum.Sum(builders);
    }

    private static TelemetryStatisticsResult BuildOne(IEnumerable<TelemetryRow> rows) => BuildReaders(ProducerReaders(rows));

    internal static TelemetryStatisticsResult BuildReaders(
        IReadOnlyList<Func<IEnumerable<TelemetryRow>>> readers,
        IReadOnlyList<(int Producer, int SegNo)> coverage = null
    )
    {
        var statistics = new TelemetryStatistics(new TelemetryRun(readers), coverage ?? []);
        return statistics.Finish();
    }

    private static IReadOnlyList<Func<IEnumerable<TelemetryRow>>> ProducerReaders(IEnumerable<TelemetryRow> rows)
    {
        var materialized = rows as IList<TelemetryRow> ?? rows.ToList();
        return materialized.Select(row => row.Producer)
                           .Distinct()
                           .Order()
                           .Select(producer => (Func<IEnumerable<TelemetryRow>>)(() => materialized.Where(row => row.Producer == producer)))
                           .ToList();
    }

    private TelemetryStatisticsResult Finish()
    {
        _keptHits = TelemetryImpacts.KeptOrders(Run);
        foreach (var row in Run.Rows)
        {
            switch (row.Kind)
            {
                case 1:            Shot(row); break;
                case 2 or 3:       Hit(row); break;
                case 5:            Wound(row); break;
                case 6:            VehicleDamage(row); break;
                case 7 or 8 or 15: Medical(row); break;
                case 16:
                    if (Player(Run.Uid(row.Id(0), row.Time)) is { } placer) placer.ExplosivesPlaced++;
                    break;
            }
        }

        new TelemetryKills(this).Apply();
        TelemetryMovement.Apply(this);
        NormalizeMinDistances(_players.Values);
        Run.Samples.Clear();
        _mission.Gaps = TelemetryGaps.Find(Run, _coverage);
        TelemetryFps.Apply(this);
        return new TelemetryStatisticsResult(_players, _mission);
    }

    internal static void NormalizeMinDistances(IEnumerable<PlayerMissionStats> players)
    {
        foreach (var player in players)
        {
            foreach (var weapon in player.WeaponBreakdown.Values)
            {
                if (weapon.Hits == 0) weapon.MinEngagementDistance = 0;
                foreach (var ammo in weapon.AmmoBreakdown.Values)
                {
                    if (ammo.Hits == 0) ammo.MinEngagementDistance = 0;
                }
            }
        }
    }

    internal MissionStats Mission => _mission;

    internal PlayerMissionStats Player(string uid)
    {
        if (uid is null) return null;
        if (!_players.TryGetValue(uid, out var stats)) _players[uid] = stats = new PlayerMissionStats { PlayerUid = uid };
        return stats;
    }

    internal string Credit(string unit, long time, int rtt, string controller = "", int? role = null) =>
        CreditedUnit(unit, time, rtt, controller, role) is { } credited ? Run.Uid(credited, time) : null;

    internal string CreditedUnit(string unit, long time, int rtt, string controller = "", int? role = null)
    {
        if (controller.Length > 0) return controller;
        if (Run.UnderZeus(unit, time, rtt)) return null;
        var vehicle = Run.SeatAt(unit, time)?.Vehicle ?? (Run.IsVehicle(unit) ? unit : null);
        if (vehicle is not null)
        {
            Func<int, bool> mode = role is { } wanted ? match => match == wanted : match => match > TelemetryRun.ControlMode;
            if (Run.ControlAmbiguous(vehicle, time, rtt, mode)) return null;
            if (Run.ControlOf(vehicle, time, rtt, mode) is { } control) return control.Player;
        }

        return unit;
    }

    internal static string Key(string key)
    {
        key = (key ?? "").Replace(".", "").TrimStart('$');
        return string.IsNullOrWhiteSpace(key) ? "unknown" : key;
    }

    internal static CasualtyStats Casualties(MissionStats mission, string side)
    {
        side = Key(side);
        if (!mission.CasualtiesBySide.TryGetValue(side, out var casualties)) mission.CasualtiesBySide[side] = casualties = new CasualtyStats();
        return casualties;
    }

    private string Category(string ammo)
    {
        var simulation = Run.Classes.TryGetValue(ammo, out var facts) ? facts.Extra : "";
        if (BallisticSimulations.Contains(simulation)) return "ballistic";
        return ExplosiveSimulations.Contains(simulation) ? "explosive" : "other";
    }

    private void Shot(TelemetryRow row)
    {
        var shot = Run.Shots[(row.Producer, (long)row.Number(1))];
        if (Player(Credit(shot.Shooter, shot.Time, shot.Rtt, shot.Controller)) is not { } stats) return;
        stats.TotalShots++;
        switch (Category(shot.Ammo))
        {
            case "ballistic": stats.BallisticShots++; break;
            case "explosive": stats.ExplosiveShots++; break;
            default:          stats.OtherShots++; break;
        }

        var weapon = Weapon(stats, shot.Weapon);
        weapon.Shots++;
        Ammo(weapon, shot.Ammo).Shots++;
    }

    private void Hit(TelemetryRow row)
    {
        if (!Run.Shots.TryGetValue((row.Producer, (long)row.Number(0)), out var shot)) return;
        var target = row.Id(1);
        var targetType = Run.TargetType(target);
        if (targetType is null || target == shot.Shooter) return;
        if (!_keptHits.Contains(row.Order) || Player(Credit(shot.Shooter, shot.Time, shot.Rtt, shot.Controller)) is not { } stats) return;
        var distance = Math.Round(Math.Sqrt(Math.Pow(row.Number(2) - shot.Origin[0], 2) + Math.Pow(row.Number(3) - shot.Origin[1], 2)));
        var bodyPart = row.Kind == 2 && targetType == "infantry" ? BodyPart(row.Strings(5)) : "";

        stats.TotalHits++;
        stats.HitsByTargetType[targetType] = stats.HitsByTargetType.GetValueOrDefault(targetType) + 1;
        switch (Category(shot.Ammo))
        {
            case "ballistic": stats.BallisticHits++; break;
            case "explosive": stats.ExplosiveHits++; break;
            default:          stats.OtherHits++; break;
        }

        var weapon = Weapon(stats, shot.Weapon);
        var ammo = Ammo(weapon, shot.Ammo);
        weapon.Hits++;
        ammo.Hits++;
        weapon.EngagementDistanceSum += distance;
        weapon.MinEngagementDistance = Math.Min(weapon.MinEngagementDistance, distance);
        weapon.MaxEngagementDistance = Math.Max(weapon.MaxEngagementDistance, distance);
        ammo.EngagementDistanceSum += distance;
        ammo.MinEngagementDistance = Math.Min(ammo.MinEngagementDistance, distance);
        ammo.MaxEngagementDistance = Math.Max(ammo.MaxEngagementDistance, distance);
        if (bodyPart.Length == 0) return;
        stats.BodyPartHits[bodyPart] = stats.BodyPartHits.GetValueOrDefault(bodyPart) + 1;
        ammo.BodyPartHits[bodyPart] = ammo.BodyPartHits.GetValueOrDefault(bodyPart) + 1;
    }

    internal static string BodyPart(IEnumerable<string> selections)
    {
        var names = selections.Select(x => x.ToLowerInvariant()).ToList();
        if (names.Any(x => x.Contains("head") || x.Contains("face") || x.Contains("neck"))) return "head";
        if (names.Any(x => x.Contains("leg") || x.Contains("foot"))) return "legs";
        if (names.Any(x => x.Contains("hand") || x.Contains("arm"))) return "arms";
        return "torso";
    }

    private void Wound(TelemetryRow row)
    {
        var victim = row.Id(0);
        var damageType = Key(row.Text(3));
        var parts = new List<(string Part, double Damage)>();
        for (var index = 4; index + 1 < row.Fields.Length; index += 2) parts.Add((row.Text(index).TrimStart('#').ToLowerInvariant(), row.Number(index + 1)));

        Casualties(_mission, Run.Identity(victim, row.Time)?.Side).Wounded++;
        if (Player(Run.Uid(victim, row.Time)) is { } wounded)
        {
            wounded.TimesWounded++;
            foreach (var part in parts.Where(x => x.Damage > 1e-3).Select(x => Key(x.Part)).Distinct())
                wounded.WoundsByBodyPart[part] = wounded.WoundsByBodyPart.GetValueOrDefault(part) + 1;
            wounded.WoundsByDamageType[damageType] = wounded.WoundsByDamageType.GetValueOrDefault(damageType) + 1;
        }

        var attacker = WoundAttacker(row);
        if (attacker is null || attacker == victim) return;
        if (Player(Credit(attacker, row.Time, row.Rtt)) is not { } dealer) return;
        var damage = parts.Sum(x => x.Damage);
        dealer.TotalDamageDealt += damage;
        dealer.DamageDealtByAmmo[damageType] = dealer.DamageDealtByAmmo.GetValueOrDefault(damageType) + damage;
    }

    internal string WoundAttacker(TelemetryRow wound)
    {
        if (wound.Id(2).Length > 0) return wound.Id(2);
        var shooter = wound.Id(1);
        if (shooter.Length == 0) return null;
        if (Run.Men.Contains(shooter)) return shooter;
        return Run.IsVehicle(shooter) ? shooter : null;
    }

    private void VehicleDamage(TelemetryRow row)
    {
        var delta = row.Number(2) - row.Number(3);
        var attacker = row.Id(5).Length > 0 ? row.Id(5) : row.Id(4);
        if (delta <= 0 || attacker.Length == 0) return;
        if (Player(Credit(attacker, row.Time, row.Rtt)) is not { } dealer) return;
        dealer.TotalDamageDealt += delta;
        dealer.DamageDealtByAmmo["unknown"] = dealer.DamageDealtByAmmo.GetValueOrDefault("unknown") + delta;
    }

    private void Medical(TelemetryRow row)
    {
        if (row.Text(1) != "1") return;
        var unit = row.Id(0);
        if (row.Kind == 7) Casualties(_mission, Run.Identity(unit, row.Time)?.Side).Unconscious++;
        if (Player(Run.Uid(unit, row.Time)) is not { } stats) return;
        switch (row.Kind)
        {
            case 7:  stats.TimesUnconscious++; break;
            case 8:  stats.TimesInCardiacArrest++; break;
            default: stats.TimesInComa++; break;
        }
    }

    private static WeaponStats Weapon(PlayerMissionStats stats, string weapon)
    {
        weapon = Key(weapon);
        if (!stats.WeaponBreakdown.TryGetValue(weapon, out var weaponStats)) stats.WeaponBreakdown[weapon] = weaponStats = new WeaponStats();
        return weaponStats;
    }

    private static AmmoStats Ammo(WeaponStats weapon, string ammo)
    {
        ammo = Key(ammo);
        if (!weapon.AmmoBreakdown.TryGetValue(ammo, out var ammoStats)) weapon.AmmoBreakdown[ammo] = ammoStats = new AmmoStats();
        return ammoStats;
    }
}
