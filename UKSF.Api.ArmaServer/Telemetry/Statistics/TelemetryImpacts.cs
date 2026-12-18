namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal static class TelemetryImpacts
{
    private const long CallbackWindow = 100;
    private const double CallbackMetres = 2;

    public static HashSet<int> KeptOrders(TelemetryRun run)
    {
        var kept = new HashSet<int>();
        var hullHits = new List<(TelemetryRow Row, string Selection)>();
        foreach (var row in run.Rows)
        {
            if (row.Kind is not (2 or 3) || !run.Shots.TryGetValue((row.Producer, (long)row.Number(0)), out var shot)) continue;
            if (run.IsVehicle(row.Id(1)) && run.Classes.TryGetValue(shot.Ammo, out var facts) && TelemetryStatistics.ExplosiveSimulations.Contains(facts.Extra))
            {
                var selection = Selection(row);
                if (hullHits.Any(x => Duplicate(x.Row, x.Selection, row, selection))) continue;
                hullHits.Add((row, selection));
            }

            kept.Add(row.Order);
        }

        return kept;
    }

    private static bool Duplicate(TelemetryRow kept, string keptSelection, TelemetryRow row, string selection) =>
        kept.Producer == row.Producer &&
        kept.Number(0) == row.Number(0) &&
        kept.Id(1) == row.Id(1) &&
        Math.Abs(kept.Time - row.Time) <= CallbackWindow &&
        Metres(kept, row) <= CallbackMetres &&
        (keptSelection == selection || keptSelection.Length == 0 || selection.Length == 0);

    private static double Metres(TelemetryRow left, TelemetryRow right) =>
        Math.Sqrt(
            Math.Pow(left.Number(2) - right.Number(2), 2) + Math.Pow(left.Number(3) - right.Number(3), 2) + Math.Pow(left.Number(4) - right.Number(4), 2)
        );

    private static string Selection(TelemetryRow row) =>
        string.Join(
            "|",
            row.List(5)
               .EnumerateArray()
               .Where(x => x.ValueKind == System.Text.Json.JsonValueKind.String)
               .Select(x => x.GetString())
               .OrderBy(x => x, StringComparer.Ordinal)
        );
}
