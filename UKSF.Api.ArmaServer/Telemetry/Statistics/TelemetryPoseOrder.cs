namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal static class TelemetryPoseOrder
{
    internal const long ReorderWindowMs = 5_000;

    public static IEnumerable<TelemetryRow> InOrder(IReadOnlyList<Func<IEnumerable<TelemetryRow>>> readers, IEnumerable<TelemetryRow> retained)
    {
        var owners = Claims(retained);
        if (readers.Count == 0) yield break;
        if (readers.Count == 1)
        {
            foreach (var row in readers[0]().Where(row => row.Kind == 0))
                if (Counts(owners, row))
                    yield return row;
            yield break;
        }

        var cursors = readers.Select(read => new Cursor(read().Where(row => row.Kind == 0).GetEnumerator())).ToList();
        try
        {
            foreach (var cursor in cursors) cursor.Fill();
            while (cursors.Any(cursor => cursor.Pending.Count > 0))
            {
                var safe = cursors.All(cursor => cursor.Ended)
                    ? long.MaxValue
                    : cursors.Where(cursor => !cursor.Ended).Min(cursor => cursor.MaxSeen - ReorderWindowMs);
                var ready = new List<TelemetryRow>();
                foreach (var cursor in cursors) cursor.Take(safe, ready);
                foreach (var row in ready.OrderBy(row => row.Time).ThenBy(row => row.Producer))
                    if (Counts(owners, row))
                        yield return row;
                if (cursors.All(cursor => cursor.Ended)) yield break;
                cursors.Where(cursor => !cursor.Ended).OrderBy(cursor => cursor.MaxSeen).First().Fill();
            }
        }
        finally
        {
            foreach (var cursor in cursors) cursor.Dispose();
        }
    }

    private static Dictionary<string, List<(long Time, int Producer)>> Claims(IEnumerable<TelemetryRow> retained)
    {
        var claims = new Dictionary<string, List<(long Time, int Producer)>>();
        foreach (var row in retained.Where(row => row.Kind == 12))
        {
            var id = row.Id(0);
            if (id.Length == 0) continue;
            if (!claims.TryGetValue(id, out var list)) claims[id] = list = [];
            list.Add((row.Time, row.Producer));
        }

        foreach (var list in claims.Values) list.Sort((left, right) => left.Time.CompareTo(right.Time));
        return claims;
    }

    private static bool Counts(Dictionary<string, List<(long Time, int Producer)>> claims, TelemetryRow row)
    {
        if (!claims.TryGetValue(row.Id(0), out var list)) return true;
        int? owner = null;
        foreach (var claim in list)
        {
            if (claim.Time >= row.Time) break;
            owner = claim.Producer;
        }

        return owner is null || owner == row.Producer;
    }

    private sealed class Cursor(IEnumerator<TelemetryRow> source) : IDisposable
    {
        public List<TelemetryRow> Pending { get; } = [];
        public long MaxSeen { get; private set; } = long.MinValue;
        public bool Ended { get; private set; }

        public void Fill()
        {
            if (Ended) return;
            if (!source.MoveNext())
            {
                Ended = true;
                return;
            }

            var row = source.Current;
            if (row.Time > MaxSeen) MaxSeen = row.Time;
            Pending.Add(row);
        }

        public void Take(long safe, List<TelemetryRow> ready)
        {
            for (var index = Pending.Count - 1; index >= 0; index--)
            {
                if (Pending[index].Time > safe) continue;
                ready.Add(Pending[index]);
                Pending.RemoveAt(index);
            }
        }

        public void Dispose() => source.Dispose();
    }
}
