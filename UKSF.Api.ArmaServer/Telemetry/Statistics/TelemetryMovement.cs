using System.Globalization;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal static class TelemetryMovement
{
    private const double TeleportStep = 100;

    public static void Apply(TelemetryStatistics statistics)
    {
        var run = statistics.Run;
        var paths = run.Rows.Where(x => x.Kind == 0).GroupBy(x => x.Id(0)).ToDictionary(x => x.Key, x => x.ToList());
        foreach (var (id, path) in paths.Where(x => run.Men.Contains(x.Key)))
        {
            for (var index = 1; index < path.Count; index++)
            {
                var (from, to) = (path[index - 1], path[index]);
                if (run.Seats.Any(x => x.Unit == id && x.From < to.Time && x.To > from.Time)) continue;
                var step = Distance(from, to);
                if (step > TeleportStep || statistics.Player(run.Uid(id, to.Time)) is not { } stats) continue;
                stats.DistanceOnFoot += step;
            }
        }

        foreach (var seat in run.Seats)
        {
            if (statistics.Player(run.Uid(seat.Unit, seat.From)) is not { } stats || !paths.TryGetValue(seat.Vehicle, out var path)) continue;
            var inside = path.Where(x => x.Time >= seat.From && x.Time <= seat.To).ToList();
            for (var index = 1; index < inside.Count; index++) stats.DistanceInVehicle += Distance(inside[index - 1], inside[index]);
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

    private static double Distance(TelemetryRow from, TelemetryRow to) =>
        Math.Sqrt(Math.Pow(to.Number(1) - from.Number(1), 2) + Math.Pow(to.Number(2) - from.Number(2), 2) + Math.Pow(to.Number(3) - from.Number(3), 2));
}
