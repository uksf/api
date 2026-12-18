namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal sealed record TelemetryDeathOutcome(
    string Method,
    string Attacker = null,
    string Uid = null,
    string Weapon = null,
    string Ammo = null,
    bool Indirect = false
);

internal sealed class TelemetryOutcomes
{
    private static readonly string[] CollisionTypes = ["collision", "vehiclecrash"];
    private const long ControlLead = 1000;

    private readonly TelemetryStatistics _statistics;
    private readonly Dictionary<string, List<TelemetryRow>> _unconscious = [];
    private readonly Dictionary<string, List<TelemetryRow>> _wounds = [];
    private readonly List<TelemetryImpact> _impacts;
    private readonly TelemetryWoundMatch _matched;

    public TelemetryOutcomes(TelemetryStatistics statistics)
    {
        _statistics = statistics;
        foreach (var row in Run.Rows)
        {
            if (row.Kind == 5) Add(_wounds, row.Id(0), row);
            if (row.Kind == 7) Add(_unconscious, row.Id(0), row);
        }

        _impacts = TelemetryImpacts.Read(Run);
        _matched = new TelemetryWoundMatch(_wounds.SelectMany(x => x.Value), _impacts, Run);
    }

    private TelemetryRun Run => _statistics.Run;

    public List<(TelemetryRow Death, TelemetryDeathOutcome Outcome)> Resolve()
    {
        var deaths = Run.Rows.Where(x => x.Kind == 4).ToList();
        var raw = new Dictionary<int, TelemetryDeathOutcome>();
        foreach (var death in deaths.Where(x => Run.TargetType(x.Id(0)) == "vehicle")) raw[death.Order] = ResolveVehicle(death);
        foreach (var death in deaths.Where(x => Run.TargetType(x.Id(0)) != "vehicle")) raw[death.Order] = Crew(death, deaths, raw) ?? ResolvePerson(death);
        return deaths.Select(x => (x, Classify(x, raw[x.Order]))).ToList();
    }

    private TelemetryDeathOutcome ResolveVehicle(TelemetryRow death)
    {
        if (death.Id(1) == death.Id(0) && death.Id(2).Length == 0) return new TelemetryDeathOutcome("scripted");
        var chosen = Choose(VehicleCandidates(death));
        if (chosen.Ambiguous) return new TelemetryDeathOutcome("ambiguous");
        if (chosen.Impact is { } impact) return FromImpact(death, impact, false);
        if (VehicleKiller(death)) return CollisionOutcome(death, null);
        return Unarmed(death);
    }

    private TelemetryDeathOutcome ResolvePerson(TelemetryRow death)
    {
        var (victim, killer, instigator) = (death.Id(0), death.Id(1), death.Id(2));
        if (killer == victim && instigator == victim) return new TelemetryDeathOutcome("self");
        if (killer == victim && instigator.Length == 0) return Respawned(death);
        var wound = LastWound(victim, death.Time, TelemetryRun.WoundWindow);
        if (wound is not null && CollisionTypes.Contains(wound.Text(3))) return CollisionOutcome(death, wound);
        if (VehicleKiller(death)) return CollisionOutcome(death, wound);
        if (wound is not null && _matched.Ambiguous(wound)) return new TelemetryDeathOutcome("ambiguous");
        if (wound is not null && _matched.Impact(wound) is { } impact) return FromImpact(death, impact, death.Time - wound.Time > TelemetryRun.WoundWindow);
        if (wound is not null)
            return FromAttacker(death, _statistics.WoundAttacker(wound), wound.Time, wound.Rtt, death.Time - wound.Time > TelemetryRun.WoundWindow);
        var chosen = Choose(VehicleCandidates(death));
        if (chosen.Ambiguous) return new TelemetryDeathOutcome("ambiguous");
        if (chosen.Impact is { } bare) return FromImpact(death, bare, false);
        return Unarmed(death);
    }

    private TelemetryDeathOutcome Crew(TelemetryRow death, List<TelemetryRow> deaths, Dictionary<int, TelemetryDeathOutcome> raw)
    {
        var seat = Run.SeatCovering(death.Id(0), death.Time);
        if (seat is null) return null;
        foreach (var row in deaths)
        {
            if (Run.TargetType(row.Id(0)) != "vehicle" || row.Id(0) != seat.Vehicle) continue;
            if (Math.Abs(death.Time - row.Time) > (long)death.Rtt + row.Rtt) continue;
            if (seat.From > row.Time || row.Time > seat.To) continue;
            return raw.GetValueOrDefault(row.Order);
        }

        return null;
    }

    private TelemetryDeathOutcome FromImpact(TelemetryRow death, TelemetryImpact impact, bool indirect)
    {
        var credit = CreditImpact(death, impact);
        return new TelemetryDeathOutcome(
            credit.Method,
            impact.Shot.Shooter,
            credit.Uid,
            TelemetryStatistics.Key(impact.Shot.Weapon),
            TelemetryStatistics.Key(impact.Shot.Ammo),
            indirect
        );
    }

    private TelemetryCredit CreditImpact(TelemetryRow death, TelemetryImpact impact)
    {
        var credit = _statistics.Credit(impact.Shot.Shooter, impact.Shot.Time, impact.Shot.Rtt, impact.Shot.Controller);
        if (credit.Method == "uavOperator") return credit;
        var killer = death.Id(1);
        var instigator = death.Id(2);
        if (!Run.IsVehicle(killer) || instigator.Length == 0) return credit;
        var control = Run.ControlOf(killer, impact.Shot.Time, impact.Shot.Rtt, mode => mode > TelemetryRun.ControlMode, ControlLead);
        return control is not null && control.Player == instigator ? new TelemetryCredit(Run.Uid(instigator, impact.Shot.Time), "uavOperator") : credit;
    }

    private (TelemetryImpact Impact, bool Ambiguous) Choose(List<(TelemetryImpact Impact, int Rank, long Gap)> candidates)
    {
        if (candidates.Count == 0) return (null, false);
        candidates.Sort((left, right) =>
            {
                var rank = left.Rank.CompareTo(right.Rank);
                if (rank != 0) return rank;
                var gap = left.Gap.CompareTo(right.Gap);
                return gap != 0 ? gap : left.Impact.Identity.CompareTo(right.Impact.Identity);
            }
        );
        var best = candidates[0];
        var tied = candidates.Where(x => x.Rank == best.Rank && x.Gap == best.Gap).ToList();
        if (tied.Any(x => x.Impact.Shot.Shooter != best.Impact.Shot.Shooter || x.Impact.Shot.Weapon != best.Impact.Shot.Weapon)) return (null, true);
        return (best.Impact, false);
    }

    private List<(TelemetryImpact Impact, int Rank, long Gap)> VehicleCandidates(TelemetryRow death)
    {
        var list = new List<(TelemetryImpact, int, long)>();
        foreach (var impact in _impacts)
        {
            if (impact.Target != death.Id(0) || impact.Time > death.Time) continue;
            var gap = death.Time - impact.Time;
            if (gap > TelemetryRun.HitWindow + impact.Shot.Rtt + death.Rtt) continue;
            var rank = DeathRank(impact, death);
            if (rank is null) continue;
            list.Add((impact, rank.Value, gap));
        }

        return list;
    }

    private int? DeathRank(TelemetryImpact impact, TelemetryRow death)
    {
        var shooter = impact.Shot.Shooter;
        if (death.Id(2).Length > 0 && shooter == death.Id(2)) return 0;
        if (shooter == death.Id(1)) return 1;
        var seat = Run.SeatAt(shooter, impact.Time);
        return seat is not null && seat.Vehicle == death.Id(1) ? 2 : null;
    }

    private TelemetryDeathOutcome CollisionOutcome(TelemetryRow death, TelemetryRow wound)
    {
        var vehicle = wound?.Text(3) == "vehiclecrash"      ? Run.SeatCovering(death.Id(0), death.Time)?.Vehicle :
            wound is not null && Run.IsVehicle(wound.Id(1)) ? wound.Id(1) :
            Run.IsVehicle(death.Id(1))                      ? death.Id(1) : null;
        var driver = vehicle is null ? null : Run.DriverCovering(vehicle, death.Time);
        if (driver is null || driver == death.Id(0)) return new TelemetryDeathOutcome("collision");
        return new TelemetryDeathOutcome("collision", driver, _statistics.Credit(driver, death.Time, death.Rtt).Uid);
    }

    private TelemetryDeathOutcome Respawned(TelemetryRow death)
    {
        var states = _unconscious.GetValueOrDefault(death.Id(0));
        if (states is null) return new TelemetryDeathOutcome("scripted");
        var unconscious = states.LastOrDefault(x => AtOrBefore(x, death.Time, death.Order));
        if (unconscious?.Text(1) != "1") return new TelemetryDeathOutcome("scripted");
        var clear = states.LastOrDefault(x => x.Text(1) != "1" && Before(x, unconscious));
        var wound = _wounds.GetValueOrDefault(death.Id(0))?.LastOrDefault(x => After(x, clear) && AtOrBefore(x, death.Time, death.Order));
        var attacker = wound is null ? null : _statistics.WoundAttacker(wound);
        if (attacker is null || attacker == death.Id(0) || !Hostile(attacker, death.Id(0), death.Time)) return new TelemetryDeathOutcome("scripted");
        if (_matched.Ambiguous(wound)) return new TelemetryDeathOutcome("ambiguous", Indirect: true);
        if (_matched.Impact(wound) is { } impact) return FromImpact(death, impact, true);
        return FromAttacker(death, attacker, wound.Time, wound.Rtt, true);
    }

    private TelemetryDeathOutcome Unarmed(TelemetryRow death)
    {
        var attacker = death.Id(2).Length > 0 ? death.Id(2) : death.Id(1);
        var wound = LastWound(death.Id(0), death.Time, TelemetryRun.AssistWindow);
        if (attacker.Length == 0) return new TelemetryDeathOutcome(wound is null ? "scripted" : "unattributed");
        if (Run.Identity(attacker, death.Time) is null && !Run.IsVehicle(attacker)) return new TelemetryDeathOutcome("unattributed");
        return FromAttacker(death, attacker, death.Time, death.Rtt, false);
    }

    private TelemetryDeathOutcome FromAttacker(TelemetryRow death, string attacker, long time, int rtt, bool indirect)
    {
        if (attacker is null) return new TelemetryDeathOutcome("unattributed", Indirect: indirect);
        var credit = _statistics.Credit(attacker, time, rtt, "", Role(attacker, time));
        return new TelemetryDeathOutcome(credit.Method, attacker, credit.Uid, Indirect: indirect);
    }

    private TelemetryDeathOutcome Classify(TelemetryRow death, TelemetryDeathOutcome outcome)
    {
        if (Run.TargetType(death.Id(0)) == "vehicle") return outcome;
        if (outcome.Method is "self" or "scripted" or "collision" or "unattributed" or "ambiguous") return outcome;
        var target = Run.Identity(death.Id(0), death.Time);
        if (target?.Captive == true) return outcome with { Method = "captives" };
        if (target?.Side == "CIV") return outcome with { Method = "civilians" };
        var attacker = outcome.Attacker is null ? null : Run.Identity(outcome.Attacker, death.Time);
        if (target is not null && attacker is not null && target.Side == attacker.Side) return outcome with { Method = "friendlyFire" };
        if (target is null || target.Side is "" or "UNKNOWN") return outcome with { Method = "missingEvidence", Uid = null };
        if (target.Side == "GUER") return outcome with { Method = "neutral", Uid = null };
        if (attacker?.Side is not ("WEST" or "EAST") || target.Side is not ("WEST" or "EAST") || attacker.Side == target.Side)
            return outcome with { Method = "missingEvidence", Uid = null };
        return outcome;
    }

    private bool VehicleKiller(TelemetryRow death) =>
        Run.IsVehicle(death.Id(1)) && !Run.Men.Contains(death.Id(1)) && (death.Id(2).Length == 0 || death.Id(2) == death.Id(0));

    private bool Hostile(string attacker, string victim, long time) =>
        Run.Identity(attacker, time)?.Side is "WEST" or "EAST" &&
        Run.Identity(victim, time)?.Side is "WEST" or "EAST" &&
        Run.Identity(attacker, time)?.Side != Run.Identity(victim, time)?.Side;

    private TelemetryRow LastWound(string victim, long time, long window) =>
        _wounds.GetValueOrDefault(victim)?.LastOrDefault(x => x.Time <= time && time - x.Time <= window);

    private int? Role(string unit, long time)
    {
        var seat = Run.SeatAt(unit, time);
        if (seat?.Role is "gunner" or "turret") return 3;
        if (seat?.Role == "driver" || Run.IsVehicle(unit)) return 2;
        return null;
    }

    private static bool AtOrBefore(TelemetryRow row, long time, int order) => row.Time < time || row.Time == time && row.Order <= order;

    private static bool Before(TelemetryRow row, TelemetryRow other) => row.Time < other.Time || row.Time == other.Time && row.Order < other.Order;

    private static bool After(TelemetryRow row, TelemetryRow opened) =>
        opened is null || row.Time > opened.Time || row.Time == opened.Time && row.Order > opened.Order;

    private static void Add(Dictionary<string, List<TelemetryRow>> index, string key, TelemetryRow value)
    {
        if (!index.TryGetValue(key, out var list)) index[key] = list = [];
        list.Add(value);
    }
}
