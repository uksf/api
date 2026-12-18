using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal sealed record TelemetryKillOutcome(string Method, string Attacker = null, string Uid = null, bool Indirect = false);

internal sealed class TelemetryKills
{
    private static readonly string[] CollisionTypes = ["collision", "vehiclecrash"];

    private readonly Dictionary<string, List<(long Time, TelemetryShot Shot)>> _hits = [];
    private readonly TelemetryWoundHits _matched;
    private readonly TelemetryStatistics _statistics;
    private readonly Dictionary<string, List<TelemetryRow>> _unconscious = [];
    private readonly Dictionary<string, List<TelemetryRow>> _wounds = [];

    public TelemetryKills(TelemetryStatistics statistics)
    {
        _statistics = statistics;
        foreach (var row in Run.Rows)
        {
            if (row.Kind is 2 or 3 && Run.Shots.TryGetValue((row.Producer, (long)row.Number(0)), out var shot)) Add(_hits, row.Id(1), (row.Time, shot));
            if (row.Kind == 5) Add(_wounds, row.Id(0), row);
            if (row.Kind == 7) Add(_unconscious, row.Id(0), row);
        }

        _matched = new TelemetryWoundHits(_wounds, _hits, MatchesWound);
    }

    private TelemetryRun Run => _statistics.Run;

    public void Apply()
    {
        foreach (var row in Run.Rows.Where(x => x.Kind == 4))
        {
            var victim = row.Id(0);
            var vehicle = Run.TargetType(victim) == "vehicle";
            if (vehicle) _statistics.Mission.VehiclesDestroyed++;
            else TelemetryStatistics.Casualties(_statistics.Mission, Run.Identity(victim, row.Time)?.Side).Killed++;
            var outcome = Decide(row, vehicle);
            _statistics.Mission.KillsByMethod[outcome.Method] = _statistics.Mission.KillsByMethod.GetValueOrDefault(outcome.Method) + 1;
            if (!vehicle && outcome.Method is "direct" or "vehicleCrew" or "uavOperator" or "zeusRemoteControl")
                _statistics.Mission.KillsByMethod["armedUnverified"] = _statistics.Mission.KillsByMethod.GetValueOrDefault("armedUnverified") + 1;
            Credit(row, outcome, vehicle);
        }
    }

    private TelemetryKillOutcome Decide(TelemetryRow row, bool vehicle)
    {
        if (!vehicle && Join(row) is { } joined) return Classify(row, joined);
        var resolved = Resolve(row);
        if (vehicle) return resolved;
        return Classify(row, resolved);
    }

    private TelemetryKillOutcome Classify(TelemetryRow row, TelemetryKillOutcome outcome)
    {
        if (outcome.Method is "self" or "scripted" or "collision" or "unattributed" or "ambiguous") return outcome;
        var target = Run.Identity(row.Id(0), row.Time);
        if (target?.Captive == true) return outcome with { Method = "captives" };
        if (target?.Side == "CIV") return outcome with { Method = "civilians" };
        var attacker = outcome.Attacker is null ? null : Run.Identity(outcome.Attacker, row.Time);
        if (target is not null && attacker is not null && target.Side == attacker.Side) return outcome with { Method = "friendlyFire" };
        if (target is null || target.Side is "" or "UNKNOWN") return outcome with { Method = "missingEvidence", Uid = null };
        if (target.Side == "GUER") return outcome with { Method = "neutral", Uid = null };
        if (!HostilePair(attacker?.Side, target.Side)) return outcome with { Method = "missingEvidence", Uid = null };
        return outcome;
    }

    private TelemetryKillOutcome Resolve(TelemetryRow row)
    {
        var (victim, killer, instigator, time) = (row.Id(0), row.Id(1), row.Id(2), row.Time);
        var lastWound = LastWound(victim, time, TelemetryRun.AssistWindow);
        if (killer == victim && instigator == victim) return new TelemetryKillOutcome("self");
        if (killer == victim && instigator.Length == 0) return Respawned(victim, time, row.Order);
        if (Matched(victim, time) is { } matched) return FromMatched(row, matched.Wound, matched.Hit);
        if (Collision(row, LastWound(victim, time, TelemetryRun.WoundWindow)) is { } collision) return collision;
        if (killer.Length == 0 && instigator.Length == 0) return new TelemetryKillOutcome(lastWound is null ? "scripted" : "unattributed");
        var attacker = instigator.Length > 0 ? instigator : killer;
        if (Run.Identity(attacker, time) is null && !Run.IsVehicle(attacker)) return new TelemetryKillOutcome("unattributed");
        var shot = CreditShot(victim, attacker, time);
        var when = shot?.Time ?? time;
        var credit = _statistics.Credit(attacker, when, shot?.Rtt ?? row.Rtt, shot?.Controller ?? "", shot is null ? Role(attacker, time) : null);
        var attackerWound = _wounds.GetValueOrDefault(victim)?.LastOrDefault(x => x.Time <= time && _statistics.WoundAttacker(x) == attacker);
        return new TelemetryKillOutcome(credit.Method, attacker, credit.Uid, attackerWound is not null && time - attackerWound.Time > TelemetryRun.WoundWindow);
    }

    private TelemetryKillOutcome Respawned(string victim, long time, int deathOrder)
    {
        var states = _unconscious.GetValueOrDefault(victim);
        if (states is null) return new TelemetryKillOutcome("scripted");
        var unconscious = states.LastOrDefault(x => AtOrBefore(x, time, deathOrder));
        if (unconscious?.Text(1) != "1") return new TelemetryKillOutcome("scripted");
        var clear = states.LastOrDefault(x => x.Text(1) != "1" && Before(x, unconscious));
        var lastWound = _wounds.GetValueOrDefault(victim)?.LastOrDefault(x => After(x, clear) && AtOrBefore(x, time, deathOrder));
        if (lastWound is null) return new TelemetryKillOutcome("scripted");
        var attacker = _statistics.WoundAttacker(lastWound);
        if (attacker is null || attacker == victim || !Hostile(attacker, victim, time)) return new TelemetryKillOutcome("scripted");
        var credit = _statistics.Credit(attacker, lastWound.Time, lastWound.Rtt);
        return new TelemetryKillOutcome(credit.Method, attacker, credit.Uid, true);
    }

    private TelemetryKillOutcome Collision(TelemetryRow row, TelemetryRow wound)
    {
        var (victim, killer, instigator, time) = (row.Id(0), row.Id(1), row.Id(2), row.Time);
        var woundType = wound is not null && CollisionTypes.Contains(wound.Text(3)) ? wound.Text(3) : null;
        var vehicleKiller = Run.IsVehicle(killer) && !Run.Men.Contains(killer) && (instigator.Length == 0 || instigator == victim);
        if (woundType is null && !vehicleKiller) return null;
        if (Run.Men.Contains(instigator) &&
            wound is not null &&
            _hits.GetValueOrDefault(victim, []).Any(x => x.Shot.Shooter == instigator && MatchesWound(x, wound))) return null;

        var other = woundType switch
        {
            "vehiclecrash"                              => Run.SeatCovering(victim, time)?.Vehicle,
            "collision" when Run.IsVehicle(wound.Id(1)) => wound.Id(1),
            _                                           => vehicleKiller ? killer : null
        };
        var driver = other is null ? null : Run.DriverCovering(other, time);
        if (driver is null || driver == victim) return new TelemetryKillOutcome("collision");
        return new TelemetryKillOutcome("collision", driver, _statistics.Credit(driver, time, row.Rtt).Uid);
    }

    private void Credit(TelemetryRow row, TelemetryKillOutcome outcome, bool vehicle)
    {
        if (outcome.Method is not ("direct" or "vehicleCrew" or "uavOperator" or "collision" or "captives" or "friendlyFire" or "civilians")) return;
        if (_statistics.Player(outcome.Uid) is not { } stats) return;
        switch (outcome.Method)
        {
            case "collision":
                stats.Kills.Collisions++;
                return;
            case "captives":
                stats.Kills.Captives++;
                return;
            case "friendlyFire":
                stats.Kills.FriendlyFire++;
                return;
            case "civilians":
                stats.Kills.Civilians++;
                return;
        }

        var target = Run.Identity(row.Id(0), row.Time);
        if (!vehicle)
        {
            if (outcome.Indirect) stats.Kills.Indirect++;
            else stats.Kills.Direct++;
            if (outcome.Method == "vehicleCrew") stats.Kills.AsVehicleCrew++;
            if (outcome.Method == "uavOperator") stats.Kills.AsUavOperator++;
        }

        var targetType = vehicle ? "vehicle" : "infantry";
        if (!stats.KillsByTargetType.TryGetValue(targetType, out var bucket)) stats.KillsByTargetType[targetType] = bucket = new KillTargetTypeStats();
        bucket.Count++;
        var targetClass = TelemetryStatistics.Key(target?.Class);
        bucket.Types[targetClass] = bucket.Types.GetValueOrDefault(targetClass) + 1;

        if (KillingShot(row.Id(0), outcome.Attacker, row.Time) is not { } shot) return;
        var weapon = TelemetryStatistics.Key(shot.Weapon);
        var ammo = TelemetryStatistics.Key(shot.Ammo);
        if (!stats.KillsByWeapon.TryGetValue(weapon, out var weaponBucket)) stats.KillsByWeapon[weapon] = weaponBucket = new KillWeaponStats();
        weaponBucket.Count++;
        weaponBucket.Ammo[ammo] = weaponBucket.Ammo.GetValueOrDefault(ammo) + 1;
        var weaponType = TelemetryStatistics.Key(Run.Classes.TryGetValue(shot.Weapon, out var facts) ? facts.Extra : "");
        stats.KillsByWeaponType[weaponType] = stats.KillsByWeaponType.GetValueOrDefault(weaponType) + 1;
    }

    private TelemetryShot CreditShot(string victim, string attacker, long time) =>
        _hits.GetValueOrDefault(victim, [])
             .LastOrDefault(x => x.Time <= time &&
                                 time - x.Time <= TelemetryRun.HitWindow + x.Shot.Rtt &&
                                 (x.Shot.Shooter == attacker || Run.SeatAt(x.Shot.Shooter, x.Shot.Time)?.Vehicle == attacker)
             )
             .Shot;

    private TelemetryShot KillingShot(string victim, string attacker, long time)
    {
        if (Matched(victim, time) is { } matched && SameAttacker(matched.Hit, attacker)) return matched.Hit.Shot;
        var hits = _hits.GetValueOrDefault(victim, []);
        var wounded = hits.LastOrDefault(x => x.Time <= time &&
                                              SameAttacker(x, attacker) &&
                                              _wounds.GetValueOrDefault(victim, []).Any(wound => wound.Time <= time && MatchesWound(x, wound))
        );
        if (wounded.Shot is not null) return wounded.Shot;
        return hits.LastOrDefault(x => x.Time <= time && time - x.Time <= TelemetryRun.HitWindow + x.Shot.Rtt && SameAttacker(x, attacker)).Shot;
    }

    private (TelemetryRow Wound, (long Time, TelemetryShot Shot) Hit)? Matched(string victim, long time)
    {
        var wound = LastWound(victim, time, TelemetryRun.WoundWindow);
        var hit = wound is null ? null : _matched.HitFor(wound);
        return hit is null ? null : (wound, hit.Value);
    }

    private TelemetryKillOutcome FromMatched(TelemetryRow death, TelemetryRow wound, (long Time, TelemetryShot Shot) hit)
    {
        if (CollisionTypes.Contains(wound.Text(3)))
        {
            if (Collision(death, wound) is { } collision) return collision;
            if (Run.IsVehicle(hit.Shot.Shooter)) return CollisionFromHit(death, wound, hit);
        }

        var credit = _statistics.Credit(hit.Shot.Shooter, hit.Time, hit.Shot.Rtt, hit.Shot.Controller);
        return new TelemetryKillOutcome(credit.Method, hit.Shot.Shooter, credit.Uid, death.Time - wound.Time > TelemetryRun.WoundWindow);
    }

    private TelemetryKillOutcome CollisionFromHit(TelemetryRow death, TelemetryRow wound, (long Time, TelemetryShot Shot) hit)
    {
        var vehicle = Run.IsVehicle(hit.Shot.Shooter) ? hit.Shot.Shooter :
            Run.IsVehicle(wound.Id(1))                ? wound.Id(1) : null;
        var driver = vehicle is null ? null : Run.DriverCovering(vehicle, death.Time);
        if (driver is null || driver == death.Id(0)) return new TelemetryKillOutcome("collision");
        return new TelemetryKillOutcome("collision", driver, _statistics.Credit(driver, hit.Time, hit.Shot.Rtt).Uid);
    }

    private bool SameAttacker((long Time, TelemetryShot Shot) hit, string attacker) =>
        hit.Shot.Shooter == attacker || Run.SeatAt(hit.Shot.Shooter, hit.Shot.Time)?.Vehicle == attacker;

    private bool MatchesWound((long Time, TelemetryShot Shot) hit, TelemetryRow wound)
    {
        if (hit.Time > wound.Time || wound.Time - hit.Time > TelemetryRun.HitWindow + hit.Shot.Rtt + wound.Rtt) return false;
        var shooter = hit.Shot.Shooter;
        if (shooter.Length == 0) return false;
        if (shooter == wound.Id(2) || shooter == wound.Id(1)) return true;
        var seat = Run.SeatAt(shooter, hit.Time);
        return seat is not null && seat.Vehicle == wound.Id(1);
    }

    private TelemetryRow LastWound(string victim, long time, long window) =>
        _wounds.GetValueOrDefault(victim)?.LastOrDefault(x => x.Time <= time && time - x.Time <= window);

    private bool Hostile(string attacker, string victim, long time)
    {
        var attackerSide = Run.Identity(attacker, time)?.Side;
        var victimSide = Run.Identity(victim, time)?.Side;
        return HostilePair(attackerSide, victimSide);
    }

    private TelemetryKillOutcome Join(TelemetryRow death)
    {
        var seat = Run.SeatCovering(death.Id(0), death.Time);
        if (seat is null) return null;
        TelemetryRow vehicleDeath = null;
        foreach (var row in Run.Rows)
        {
            if (row.Kind != 4 || row.Id(0) != seat.Vehicle) continue;
            if (Math.Abs(death.Time - row.Time) > (long)death.Rtt + row.Rtt) continue;
            if (seat.From > row.Time || row.Time > seat.To) continue;
            vehicleDeath = row;
        }

        if (vehicleDeath is null) return null;
        var resolved = Resolve(vehicleDeath);
        return resolved.Uid is null ? null : resolved;
    }

    private int? Role(string unit, long time)
    {
        var seat = Run.SeatAt(unit, time);
        if (seat?.Role is "gunner" or "turret") return 3;
        if (seat?.Role == "driver" || Run.IsVehicle(unit)) return 2;
        return null;
    }

    private static bool HostilePair(string attacker, string target) => attacker is "WEST" or "EAST" && target is "WEST" or "EAST" && attacker != target;

    private static bool AtOrBefore(TelemetryRow row, long time, int order) => row.Time < time || row.Time == time && row.Order <= order;

    private static bool Before(TelemetryRow row, TelemetryRow other) => row.Time < other.Time || row.Time == other.Time && row.Order < other.Order;

    private static bool After(TelemetryRow row, TelemetryRow opened) =>
        opened is null || row.Time > opened.Time || row.Time == opened.Time && row.Order > opened.Order;

    private static void Add<T>(Dictionary<string, List<T>> index, string key, T value)
    {
        if (!index.TryGetValue(key, out var list)) index[key] = list = [];
        list.Add(value);
    }
}
