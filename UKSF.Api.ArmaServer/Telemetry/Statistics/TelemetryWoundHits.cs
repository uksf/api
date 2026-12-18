namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal sealed class TelemetryWoundHits
{
    private readonly List<(TelemetryRow Wound, long Time, TelemetryShot Shot)> _matched = [];

    public TelemetryWoundHits(
        Dictionary<string, List<TelemetryRow>> wounds,
        Dictionary<string, List<(long Time, TelemetryShot Shot)>> hits,
        Func<(long Time, TelemetryShot Shot), TelemetryRow, bool> matches
    )
    {
        var candidates = new List<(TelemetryRow Wound, long Time, TelemetryShot Shot, long Gap)>();
        foreach (var (victim, victimWounds) in wounds)
        {
            var victimHits = hits.GetValueOrDefault(victim, []);
            foreach (var wound in victimWounds)
                foreach (var hit in victimHits)
                    if (matches(hit, wound))
                        candidates.Add((wound, hit.Time, hit.Shot, wound.Time - hit.Time));
        }

        var used = new HashSet<TelemetryShot>();
        foreach (var candidate in candidates.OrderBy(x => x.Gap).ThenBy(x => x.Wound.Time).ThenBy(x => x.Wound.Order))
        {
            if (used.Contains(candidate.Shot) || _matched.Any(x => ReferenceEquals(x.Wound, candidate.Wound))) continue;
            _matched.Add((candidate.Wound, candidate.Time, candidate.Shot));
            used.Add(candidate.Shot);
        }
    }

    public (long Time, TelemetryShot Shot)? HitFor(TelemetryRow wound)
    {
        foreach (var pair in _matched)
            if (ReferenceEquals(pair.Wound, wound))
                return (pair.Time, pair.Shot);
        return null;
    }
}
