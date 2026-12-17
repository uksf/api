using System.Globalization;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal static class TelemetryMovement
{
    private const double TeleportStep = 100;

    public static void Apply(TelemetryStatistics statistics, IEnumerable<TelemetryRow> rows)
    {
        var run = statistics.Run;
        var last = new Dictionary<string, (long Time, double X, double Y, double Z)>();
        foreach (var row in rows)
        {
            if (row.Kind != 0) continue;
            var id = row.Id(0);
            var position = (row.Time, row.Number(1), row.Number(2), row.Number(3));
            if (last.TryGetValue(id, out var from)) Step(statistics, run, id, from, position);
            last[id] = position;
        }

        foreach (var status in run.Rows.Where(x => x.Kind == 33).GroupBy(x => x.Id(0)))
        {
            var samples = status.ToList();
            for (var index = 1; index < samples.Count; index++)
            {
                var used = samples[index - 1].Number(1) - samples[index].Number(1);
                var time = samples[index].Time;
                if (used <= 0 ||
                    !double.TryParse(run.ClassExtra(status.Key, time), NumberStyles.Float, CultureInfo.InvariantCulture, out var capacity)) continue;
                foreach (var seat in run.Seats.Where(x => x.Vehicle == status.Key && x.From <= time && time < x.To))
                    if (statistics.Player(run.Uid(seat.Unit, time)) is { } stats)
                        stats.TotalFuelLitres += used * capacity;
            }
        }
    }

    private static void Step(
        TelemetryStatistics statistics,
        TelemetryRun run,
        string id,
        (long Time, double X, double Y, double Z) from,
        (long Time, double X, double Y, double Z) to
    )
    {
        if (run.Men.Contains(id) &&
            !run.Seats.Any(x => x.Unit == id && x.From < to.Time && x.To > from.Time) &&
            Distance(from, to) is var step &&
            step <= TeleportStep &&
            statistics.Player(run.Uid(id, to.Time)) is { } onFoot) onFoot.DistanceOnFoot += step;

        foreach (var seat in run.Seats.Where(x => x.Vehicle == id && from.Time >= x.From && from.Time <= x.To && to.Time >= x.From && to.Time <= x.To))
            if (statistics.Player(run.Uid(seat.Unit, seat.From)) is { } seated)
                seated.DistanceInVehicle += Distance(from, to);
    }

    private static double Distance((long Time, double X, double Y, double Z) from, (long Time, double X, double Y, double Z) to) =>
        Math.Sqrt(Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2) + Math.Pow(to.Z - from.Z, 2));
}
