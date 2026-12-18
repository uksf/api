namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal sealed class TelemetryWoundMatch
{
    private readonly Dictionary<int, TelemetryImpact> _impact = [];
    private readonly HashSet<int> _ambiguous = [];

    public TelemetryWoundMatch(IEnumerable<TelemetryRow> wounds, IReadOnlyList<TelemetryImpact> impacts, TelemetryRun run)
    {
        var candidates = new List<Candidate>();
        foreach (var wound in wounds)
            foreach (var impact in impacts)
                if (Compatible(run, impact, wound, out var rank, out var ammo, out var gap))
                    candidates.Add(new Candidate(wound, impact, rank, ammo, gap));

        var usedImpacts = new HashSet<int>();
        foreach (var wound in candidates.Select(x => x.Wound).DistinctBy(x => x.Order).OrderByDescending(x => x.Time).ThenByDescending(x => x.Order))
        {
            var open = candidates.Where(x => x.Wound.Order == wound.Order && !usedImpacts.Contains(x.Impact.Identity))
                                 .OrderBy(x => x.Rank)
                                 .ThenBy(x => x.Ammo)
                                 .ThenBy(x => x.Gap)
                                 .ThenBy(x => x.Impact.Identity)
                                 .ToList();
            if (open.Count == 0) continue;
            var best = open[0];
            if (open.Any(x => x.Rank == best.Rank &&
                              x.Ammo == best.Ammo &&
                              x.Gap == best.Gap &&
                              (x.Impact.Shot.Shooter != best.Impact.Shot.Shooter || x.Impact.Shot.Weapon != best.Impact.Shot.Weapon)
                ))
            {
                _ambiguous.Add(wound.Order);
                continue;
            }

            _impact[wound.Order] = best.Impact;
            usedImpacts.Add(best.Impact.Identity);
        }
    }

    public TelemetryImpact Impact(TelemetryRow wound) => _impact.GetValueOrDefault(wound.Order);

    public bool Ambiguous(TelemetryRow wound) => _ambiguous.Contains(wound.Order);

    private static bool Compatible(TelemetryRun run, TelemetryImpact impact, TelemetryRow wound, out int rank, out int ammo, out long gap)
    {
        rank = 0;
        ammo = 0;
        gap = 0;
        if (impact.Target != wound.Id(0) || impact.Time > wound.Time) return false;
        gap = wound.Time - impact.Time;
        if (gap > TelemetryRun.HitWindow + impact.Shot.Rtt + wound.Rtt) return false;
        var shooter = impact.Shot.Shooter;
        if (shooter.Length == 0) return false;
        var instigator = wound.Id(2);
        var source = wound.Id(1);
        var seat = run.SeatAt(shooter, impact.Time);
        var explicitInstigator = instigator.Length > 0 && shooter == instigator;
        var directSource = source.Length > 0 && shooter == source;
        var seatInference = seat is not null && source.Length > 0 && seat.Vehicle == source;
        if (!explicitInstigator && !directSource && !seatInference) return false;
        rank = explicitInstigator ? 0 :
            directSource          ? 1 : 2;
        ammo = wound.Text(3).Length > 0 && wound.Text(3) == impact.Shot.Ammo ? 0 : 1;
        return true;
    }

    private sealed record Candidate(TelemetryRow Wound, TelemetryImpact Impact, int Rank, int Ammo, long Gap);
}
