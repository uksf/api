namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal sealed class TelemetryKills
{
    private readonly TelemetryStatistics _statistics;

    public TelemetryKills(TelemetryStatistics statistics) => _statistics = statistics;

    private TelemetryRun Run => _statistics.Run;

    public void Apply()
    {
        foreach (var (row, outcome) in new TelemetryOutcomes(_statistics).Resolve()) Sum(row, outcome);
    }

    private void Sum(TelemetryRow row, TelemetryDeathOutcome outcome)
    {
        var vehicle = Run.TargetType(row.Id(0)) == "vehicle";
        if (vehicle) _statistics.Mission.VehiclesDestroyed++;
        else TelemetryStatistics.Casualties(_statistics.Mission, Run.Identity(row.Id(0), row.Time)?.Side).Killed++;
        _statistics.Mission.KillsByMethod[outcome.Method] = _statistics.Mission.KillsByMethod.GetValueOrDefault(outcome.Method) + 1;
        if (!vehicle && outcome.Method is "direct" or "vehicleCrew" or "uavOperator" or "zeusRemoteControl")
            _statistics.Mission.KillsByMethod["armedUnverified"] = _statistics.Mission.KillsByMethod.GetValueOrDefault("armedUnverified") + 1;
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

        if (!vehicle)
        {
            if (outcome.Indirect) stats.Kills.Indirect++;
            else stats.Kills.Direct++;
            if (outcome.Method == "vehicleCrew") stats.Kills.AsVehicleCrew++;
            if (outcome.Method == "uavOperator") stats.Kills.AsUavOperator++;
        }

        var target = Run.Identity(row.Id(0), row.Time);
        var targetType = vehicle ? "vehicle" : "infantry";
        if (!stats.KillsByTargetType.TryGetValue(targetType, out var bucket)) stats.KillsByTargetType[targetType] = bucket = new();
        bucket.Count++;
        var targetClass = TelemetryStatistics.Key(target?.Class);
        bucket.Types[targetClass] = bucket.Types.GetValueOrDefault(targetClass) + 1;
        if (outcome.Weapon is null) return;
        var weapon = outcome.Weapon;
        var ammo = outcome.Ammo ?? "unknown";
        if (!stats.KillsByWeapon.TryGetValue(weapon, out var weaponBucket)) stats.KillsByWeapon[weapon] = weaponBucket = new();
        weaponBucket.Count++;
        weaponBucket.Ammo[ammo] = weaponBucket.Ammo.GetValueOrDefault(ammo) + 1;
        var weaponType = TelemetryStatistics.Key(Run.Classes.TryGetValue(weapon, out var facts) ? facts.Extra : "");
        stats.KillsByWeaponType[weaponType] = stats.KillsByWeaponType.GetValueOrDefault(weaponType) + 1;
    }
}
