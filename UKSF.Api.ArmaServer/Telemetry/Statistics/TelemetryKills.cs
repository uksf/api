namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal sealed class TelemetryKills
{
    private const long UavKillWindow = 5_000;

    private readonly TelemetryStatistics _statistics;
    private readonly Dictionary<string, LastHit> _lastHits = [];
    private readonly Dictionary<string, TelemetryRow> _lastWounds = [];

    public TelemetryKills(TelemetryStatistics statistics) => _statistics = statistics;

    private TelemetryRun Run => _statistics.Run;

    public void Apply()
    {
        foreach (var row in Run.Rows)
        {
            switch (row.Kind)
            {
                case 2 or 3: NoteHit(row); break;
                case 4:      Death(row); break;
                case 5:      _lastWounds[row.Id(0)] = row; break;
            }
        }
    }

    private void NoteHit(TelemetryRow row)
    {
        if (!Run.Shots.TryGetValue((row.Producer, (long)row.Number(0)), out var shot) || row.Id(1) == shot.Shooter) return;
        if (_statistics.Credit(shot.Shooter, shot.Time, shot.Rtt, shot.Controller) is { } uid) _lastHits[row.Id(1)] = new LastHit(shot, uid, row.Time);
    }

    private void Death(TelemetryRow death)
    {
        var (victim, killer, instigator) = (death.Id(0), death.Id(1), death.Id(2));
        if (killer == victim && instigator.Length == 0) return;
        var targetType = Run.TargetType(victim);
        if (targetType is null) return;
        var target = Run.Identity(victim, death.Time);
        if (targetType == "vehicle") _statistics.Mission.VehiclesDestroyed++;
        else TelemetryStatistics.Casualties(_statistics.Mission, target?.Side).Killed++;

        var (uid, indirect) = Killer(death, instigator.Length > 0 ? instigator : killer);
        if (_statistics.Player(uid) is not { } stats) return;
        if (indirect) stats.Kills.Indirect++;
        else stats.Kills.Direct++;

        if (!stats.KillsByTargetType.TryGetValue(targetType, out var bucket)) stats.KillsByTargetType[targetType] = bucket = new();
        bucket.Count++;
        var targetClass = TelemetryStatistics.Key(target?.Class);
        bucket.Types[targetClass] = bucket.Types.GetValueOrDefault(targetClass) + 1;

        if (!_lastHits.TryGetValue(victim, out var hit) || hit.Uid != uid) return;
        var weapon = TelemetryStatistics.Key(hit.Shot.Weapon);
        var ammo = TelemetryStatistics.Key(hit.Shot.Ammo);
        if (!stats.KillsByWeapon.TryGetValue(weapon, out var weaponBucket)) stats.KillsByWeapon[weapon] = weaponBucket = new();
        weaponBucket.Count++;
        weaponBucket.Ammo[ammo] = weaponBucket.Ammo.GetValueOrDefault(ammo) + 1;
        var weaponType = TelemetryStatistics.Key(Run.Classes.TryGetValue(hit.Shot.Weapon, out var facts) ? facts.Extra : "");
        stats.KillsByWeaponType[weaponType] = stats.KillsByWeaponType.GetValueOrDefault(weaponType) + 1;
    }

    private (string Uid, bool Indirect) Killer(TelemetryRow death, string attacker)
    {
        if (attacker.Length > 0)
        {
            if (_lastHits.TryGetValue(death.Id(0), out var hit) &&
                hit.Shot.Controller.Length > 0 &&
                death.Time - hit.Time < UavKillWindow &&
                VehicleOf(hit.Shot.Shooter, hit.Time) == VehicleOf(attacker, death.Time)) return (hit.Uid, false);
            if (Credit(attacker, death) is { } uid) return (uid, false);
        }

        if (!_lastWounds.TryGetValue(death.Id(0), out var wound)) return (null, false);
        var ace = wound.Id(2).Length > 0 ? wound.Id(2) : wound.Id(1);
        return ace.Length > 0 && Credit(ace, death) is { } indirectUid ? (indirectUid, true) : (null, false);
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
