namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal sealed record TelemetryImpact(
    int Identity,
    int Producer,
    long Sequence,
    string Target,
    long Time,
    double X,
    double Y,
    double Z,
    string Selection,
    TelemetryShot Shot
);

internal static class TelemetryImpacts
{
    private const long CallbackWindow = 100;
    private const double CallbackMetres = 2;

    public static List<TelemetryImpact> Read(TelemetryRun run)
    {
        var kept = new List<TelemetryImpact>();
        foreach (var row in run.Rows)
        {
            if (row.Kind is not (2 or 3) || !run.Shots.TryGetValue((row.Producer, (long)row.Number(0)), out var shot)) continue;
            var impact = new TelemetryImpact(
                row.Order,
                row.Producer,
                (long)row.Number(0),
                row.Id(1),
                row.Time,
                row.Number(2),
                row.Number(3),
                row.Number(4),
                Selection(row),
                shot
            );
            if (ExplosiveVehicle(run, impact) && kept.Any(existing => Duplicate(existing, impact))) continue;
            kept.Add(impact);
        }

        return kept;
    }

    public static HashSet<int> KeptOrders(TelemetryRun run) => Read(run).Select(x => x.Identity).ToHashSet();

    private static bool ExplosiveVehicle(TelemetryRun run, TelemetryImpact impact) =>
        run.IsVehicle(impact.Target) &&
        run.Classes.TryGetValue(impact.Shot.Ammo, out var facts) &&
        facts.Extra is "shotShell" or "shotMissile" or "shotRocket" or "shotGrenade" or "shotSubmunitions" or "shotMine" or "shotBoundingMine"
            or "shotDirectionalBomb" or "shotTimeBomb";

    private static bool Duplicate(TelemetryImpact kept, TelemetryImpact impact) =>
        kept.Producer == impact.Producer &&
        kept.Sequence == impact.Sequence &&
        kept.Target == impact.Target &&
        Math.Abs(kept.Time - impact.Time) <= CallbackWindow &&
        Metres(kept, impact) <= CallbackMetres &&
        (kept.Selection == impact.Selection || kept.Selection.Length == 0 || impact.Selection.Length == 0);

    private static double Metres(TelemetryImpact left, TelemetryImpact right) =>
        Math.Sqrt(Math.Pow(left.X - right.X, 2) + Math.Pow(left.Y - right.Y, 2) + Math.Pow(left.Z - right.Z, 2));

    private static string Selection(TelemetryRow row)
    {
        var names = row.List(5)
                       .EnumerateArray()
                       .Where(x => x.ValueKind == System.Text.Json.JsonValueKind.String)
                       .Select(x => x.GetString())
                       .OrderBy(x => x, StringComparer.Ordinal);
        return string.Join("|", names);
    }
}
