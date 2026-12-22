namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal sealed class TelemetryKills
{
    private const long UavKillWindow = 5_000;
    private const long LateImpactWindow = 250;

    private readonly TelemetryStatistics _statistics;
    private readonly Dictionary<string, LastHit> _lastHits = [];
    private readonly Dictionary<string, List<TelemetryRow>> _hitsByVictim = [];

    public TelemetryKills(TelemetryStatistics statistics) => _statistics = statistics;

    private TelemetryRun Run => _statistics.Run;

    public void Apply()
    {
        foreach (var row in Run.Rows)
        {
            if (row.Kind is not (2 or 3)) continue;
            var victim = row.Id(1);
            if (!_hitsByVictim.TryGetValue(victim, out var list)) _hitsByVictim[victim] = list = [];
            list.Add(row);
        }

        foreach (var row in Run.Rows)
        {
            switch (row.Kind)
            {
                case 2 or 3: NoteHit(row); break;
                case 4:      Death(row); break;
            }
        }
    }

    private void NoteHit(TelemetryRow row)
    {
        if (Impact(row) is { } hit) _lastHits[row.Id(1)] = hit;
    }

    private void Death(TelemetryRow death)
    {
        var (victim, killer, instigator) = (death.Id(0), death.Id(1), death.Id(2));
        if (killer == victim && instigator.Length == 0) return;
        var targetType = Run.TargetType(victim);
        if (targetType is null) return;
        var target = Run.Identity(victim, death.Time);
        if (targetType == "vehicle") _statistics.Mission.VehiclesDestroyed++;
        else if (targetType == "infantry") TelemetryStatistics.Casualties(_statistics.Mission, target?.Side).Killed++;

        var lateHits = LateHits(death);
        var launch = LaunchHit(death, lateHits);
        var (uid, indirect) = Killer(death, instigator.Length > 0 ? instigator : killer, launch);
        if (_statistics.Player(uid) is not { } stats) return;
        if (indirect) stats.Kills.Indirect++;
        else stats.Kills.Direct++;

        if (!stats.KillsByTargetType.TryGetValue(targetType, out var bucket)) stats.KillsByTargetType[targetType] = bucket = new();
        bucket.Count++;
        var targetClass = TelemetryStatistics.Key(target?.Class);
        bucket.Types[targetClass] = bucket.Types.GetValueOrDefault(targetClass) + 1;

        var hit = launch?.Uid == uid ? launch : lateHits.Find(x => x.Uid == uid) ?? _lastHits.GetValueOrDefault(victim);
        if (hit is null || hit.Uid != uid) return;
        var weapon = TelemetryStatistics.Key(hit.Shot.Weapon);
        var ammo = TelemetryStatistics.Key(hit.Shot.Ammo);
        if (!stats.KillsByWeapon.TryGetValue(weapon, out var weaponBucket)) stats.KillsByWeapon[weapon] = weaponBucket = new();
        weaponBucket.Count++;
        weaponBucket.Ammo[ammo] = weaponBucket.Ammo.GetValueOrDefault(ammo) + 1;
        var weaponType = TelemetryStatistics.Key(Run.Classes.TryGetValue(hit.Shot.Weapon, out var facts) ? facts.Extra : "");
        stats.KillsByWeaponType[weaponType] = stats.KillsByWeaponType.GetValueOrDefault(weaponType) + 1;
    }

    private (string Uid, bool Indirect) Killer(TelemetryRow death, string attacker, LastHit launch)
    {
        if (attacker.Length > 0)
        {
            if (launch is not null) return (launch.Uid, false);
            if (Credit(attacker, death) is { } uid) return (uid, false);
        }

        var ace = death.Id(3).Length > 0 ? death.Id(3) : death.Id(4);
        return ace.Length > 0 && Credit(ace, death) is { } indirectUid ? (indirectUid, true) : (null, false);
    }

    private LastHit LaunchHit(TelemetryRow death, List<LastHit> lateHits)
    {
        if (lateHits.Find(x => Accepts(death, x)) is { } late) return late;
        return _lastHits.TryGetValue(death.Id(0), out var prior) && Accepts(death, prior) ? prior : null;
    }

    private List<LastHit> LateHits(TelemetryRow death)
    {
        if (!_hitsByVictim.TryGetValue(death.Id(0), out var hits)) return [];
        return hits.Where(row => row.Producer != death.Producer && FollowsClosely(row, death)).Select(Impact).OfType<LastHit>().ToList();
    }

    private static bool FollowsClosely(TelemetryRow hit, TelemetryRow death)
    {
        var delay = hit.Time - death.Time;
        return delay == 0 ? hit.Order > death.Order : delay > 0 && delay <= LateImpactWindow + hit.Rtt + death.Rtt;
    }

    private bool Accepts(TelemetryRow death, LastHit hit) =>
        hit.Shot.Uav.Length > 0 && hit.Shot.Controller.Length > 0 && death.Time - hit.Time < UavKillWindow && UavEvidence(death, hit.Shot.Uav);

    private bool UavEvidence(TelemetryRow death, string uav)
    {
        foreach (var unit in new[] { death.Id(1), death.Id(2) })
        {
            if (unit.Length == 0) continue;
            if (unit == uav || VehicleOf(unit, death.Time) == uav) return true;
        }

        return false;
    }

    private LastHit Impact(TelemetryRow row)
    {
        if (!Run.Shots.TryGetValue((row.Producer, (long)row.Number(0)), out var shot) || row.Id(1) == shot.Shooter) return null;
        return _statistics.Credit(shot.Shooter, shot.Time, shot.Rtt, shot.Controller) is { } uid ? new LastHit(shot, uid, row.Time) : null;
    }

    private string Credit(string unit, TelemetryRow death)
    {
        int? role = Run.SeatAt(unit, death.Time)?.Role switch
        {
            "driver"             => 2,
            "gunner" or "turret" => 3,
            _                    => null
        };
        return _statistics.Credit(unit, death.Time, death.Rtt, "", role);
    }

    private string VehicleOf(string unit, long time) => Run.SeatAt(unit, time)?.Vehicle ?? unit;

    private sealed record LastHit(TelemetryShot Shot, string Uid, long Time);
}
