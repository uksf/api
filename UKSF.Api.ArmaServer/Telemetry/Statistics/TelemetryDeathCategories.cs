using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal sealed class TelemetryDeathCategories
{
    private const long CollisionWindow = 10_000;
    private const long BailOutWindow = 10_000;
    private const long CrashWoundSpread = 1_000;
    private static readonly string[] CollisionDamage = ["collision", "vehiclecrash"];

    private readonly TelemetryStatistics _statistics;
    private readonly Dictionary<string, List<TelemetryRow>> _wounds;
    private readonly Dictionary<string, List<TelemetryRow>> _unconscious;

    public TelemetryDeathCategories(TelemetryStatistics statistics)
    {
        _statistics = statistics;
        _wounds = ByVictim(5);
        _unconscious = ByVictim(7);
    }

    private TelemetryRun Run => _statistics.Run;

    public bool CountOutsideKills(KillStats kills, TelemetryIdentity victim, TelemetryIdentity attacker)
    {
        if (victim is null) return false;
        if (victim.Captive) kills.Captives++;
        else if (victim.Side == "CIV") kills.Civilians++;
        else if (victim.Side == attacker?.Side) kills.FriendlyFire++;
        else return false;
        return true;
    }

    public bool CountOutsideVehicleKills(KillStats kills, string vehicle, TelemetryIdentity attacker, IEnumerable<long> attackTimes)
    {
        var crewSides = attackTimes.Select(time => CrewSide(vehicle, time)).OfType<string>().ToList();
        if (crewSides.Count == 0) kills.EmptyVehicles++;
        else if (attacker is not null && crewSides.Contains(attacker.Side)) kills.FriendlyFire++;
        else return false;
        return true;
    }

    private string CrewSide(string vehicle, long time)
    {
        var commander = Run.Crew(vehicle, time, BailOutWindow).OrderByDescending(x => x.Role == "driver").ThenByDescending(x => x.From).FirstOrDefault();
        return commander is null ? null : Run.Identity(commander.Unit, commander.From)?.Side ?? "";
    }

    public TelemetryRow Collision(TelemetryRow death)
    {
        var wound = LastBefore(_wounds, death);
        return wound is not null && CollisionDamage.Contains(wound.Text(3)) && Caused(wound, death) ? wound : null;
    }

    public string CollisionDriver(TelemetryRow death, TelemetryRow wound)
    {
        var vehicle = wound.Text(3) == "vehiclecrash" ? Run.VehicleHolding(death.Id(0), wound.Time) :
            Run.IsVehicle(wound.Id(1))                ? wound.Id(1) : Run.VehicleHolding(wound.Id(1), wound.Time);
        var driver = vehicle is null ? null : Run.LatestDriver(vehicle, wound.Time, CollisionWindow);
        if (driver is null) return null;
        var credited = _statistics.CreditedUnit(driver, wound.Time, wound.Rtt, "", 2);
        return credited == death.Id(0) ? null : credited;
    }

    public (string Unit, string Uid)? EnemyWhoDowned(TelemetryRow death)
    {
        var victim = death.Id(0);
        var wound = _wounds.GetValueOrDefault(victim)?.LastOrDefault(x => Precedes(x, death) && x.Text(3) != "vehiclecrash");
        if (wound is null || !StayedDown(wound, death)) return null;
        if (_statistics.WoundAttacker(wound) is not { } attacker) return null;
        if (!Hostile(Run.Identity(attacker, wound.Time)?.Side, Run.Identity(victim, wound.Time)?.Side)) return null;
        var credited = _statistics.CreditedUnit(attacker, wound.Time, wound.Rtt);
        return (attacker, credited is null ? null : Run.Uid(credited, wound.Time));
    }

    private static bool Hostile(string attacker, string victim) => IsCombatant(attacker) && IsCombatant(victim) && attacker != victim;

    private static bool IsCombatant(string side) => side is "WEST" or "EAST" or "GUER";

    private bool StayedDown(TelemetryRow wound, TelemetryRow death)
    {
        if (LastBefore(_unconscious, death)?.Text(1) != "1") return false;
        var recovered = _unconscious[death.Id(0)].LastOrDefault(x => x.Text(1) != "1" && Precedes(x, death));
        return recovered is null || !Precedes(wound, recovered);
    }

    private bool KnockedOutUntilDeath(TelemetryRow wound, TelemetryRow death) =>
        StayedDown(wound, death) &&
        _unconscious[death.Id(0)].Where(x => Precedes(x, death)).Reverse().TakeWhile(x => x.Text(1) == "1").Last().Time - wound.Time is >= -CrashWoundSpread
            and <= CollisionWindow;

    private bool Caused(TelemetryRow wound, TelemetryRow death) =>
        death.Time - wound.Time <= CollisionWindow ||
        KnockedOutUntilDeath(wound, death) ||
        new[] { death.Id(1), death.Id(2) }.Any(x => x.Length > 0 && x != death.Id(0) && (x == wound.Id(1) || x == wound.Id(2)));

    private static TelemetryRow LastBefore(Dictionary<string, List<TelemetryRow>> rows, TelemetryRow death) =>
        rows.GetValueOrDefault(death.Id(0))?.LastOrDefault(x => Precedes(x, death));

    private static bool Precedes(TelemetryRow row, TelemetryRow other) => row.Time < other.Time || row.Time == other.Time && row.Order < other.Order;

    private Dictionary<string, List<TelemetryRow>> ByVictim(int kind) =>
        Run.Rows.Where(x => x.Kind == kind).GroupBy(x => x.Id(0)).ToDictionary(x => x.Key, x => x.ToList());
}
