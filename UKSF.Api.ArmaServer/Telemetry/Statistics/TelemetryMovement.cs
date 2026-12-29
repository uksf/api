using System.Globalization;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal readonly struct PoseSample(int entity, long time, int producer, double x, double y, double z, int order, bool claim, bool man)
{
    public int Entity { get; } = entity;
    public long Time { get; } = time;
    public int Producer { get; } = producer;
    public double X { get; } = x;
    public double Y { get; } = y;
    public double Z { get; } = z;
    public int Order { get; } = order;
    public bool Claim { get; } = claim;
    public bool Man { get; } = man;
}

internal static class TelemetryMovement
{
    private const double TeleportStep = 100;

    public static void Apply(TelemetryStatistics statistics)
    {
        var run = statistics.Run;
        var seatsByUnit = run.Seats.GroupBy(x => x.Unit).ToDictionary(g => g.Key, g => g.ToList());
        var seatsByVehicle = run.Seats.GroupBy(x => x.Vehicle).ToDictionary(g => g.Key, g => g.ToList());
        var samples = run.Samples;
        samples.Sort(Compare);
        var index = 0;
        while (index < samples.Count)
        {
            var entity = samples[index].Entity;
            var end = index;
            while (end < samples.Count && samples[end].Entity == entity) end++;
            Walk(statistics, samples, index, end, seatsByUnit, seatsByVehicle);
            index = end;
        }

        foreach (var status in run.Rows.Where(x => x.Kind == 33).GroupBy(x => x.Id(0)))
        {
            if (!seatsByVehicle.TryGetValue(status.Key, out var vehicleSeats)) continue;
            var fuel = status.ToList();
            for (var sample = 1; sample < fuel.Count; sample++)
            {
                var previous = fuel[sample - 1];
                var used = previous.Number(1) - fuel[sample].Number(1);
                if (used <= 0 ||
                    !double.TryParse(run.ClassExtra(status.Key, previous.Time), NumberStyles.Float, CultureInfo.InvariantCulture, out var capacity) ||
                    capacity <= 0) continue;
                foreach (var seat in vehicleSeats.Where(x => x.Role == "driver" && x.From <= previous.Time && previous.Time < x.To))
                    if (statistics.Player(run.Uid(seat.Unit, previous.Time)) is { } stats)
                        stats.TotalFuelLitres += used * capacity;
            }
        }
    }

    private static void Walk(
        TelemetryStatistics statistics,
        List<PoseSample> samples,
        int from,
        int to,
        Dictionary<string, List<TelemetrySeat>> seatsByUnit,
        Dictionary<string, List<TelemetrySeat>> seatsByVehicle
    )
    {
        int? owner = null;
        PoseSample? previous = null;
        for (var index = from; index < to; index++)
        {
            var sample = samples[index];
            if (sample.Claim)
            {
                owner = sample.Producer;
                continue;
            }

            if (owner is not null && owner != sample.Producer) continue;
            if (previous is { } prior) Step(statistics, prior, sample, seatsByUnit, seatsByVehicle);
            previous = sample;
        }
    }

    private static void Step(
        TelemetryStatistics statistics,
        PoseSample from,
        PoseSample to,
        Dictionary<string, List<TelemetrySeat>> seatsByUnit,
        Dictionary<string, List<TelemetrySeat>> seatsByVehicle
    )
    {
        var run = statistics.Run;
        var name = run.NameOf(to.Entity);
        var metres = Distance(from, to);
        var seatedAsUnit = seatsByUnit.TryGetValue(name, out var unitSeats) && unitSeats.Any(x => x.From < to.Time && x.To > from.Time);
        if (run.Men.Contains(name) && !seatedAsUnit && metres <= TeleportStep && statistics.Player(run.Uid(name, to.Time)) is { } onFoot)
            onFoot.DistanceOnFoot += metres;

        if (!seatsByVehicle.TryGetValue(name, out var vehicleSeats)) return;
        foreach (var seat in vehicleSeats.Where(x => from.Time >= x.From && from.Time <= x.To && to.Time >= x.From && to.Time <= x.To))
            if (statistics.Player(run.Uid(seat.Unit, seat.From)) is { } seated && metres <= TeleportStep)
                seated.DistanceInVehicle += metres;
    }

    private static int Compare(PoseSample left, PoseSample right)
    {
        var entity = left.Entity.CompareTo(right.Entity);
        if (entity != 0) return entity;
        var time = left.Time.CompareTo(right.Time);
        if (time != 0) return time;
        if (left.Claim != right.Claim) return left.Claim ? -1 : 1;
        return left.Order.CompareTo(right.Order);
    }

    private static double Distance(PoseSample from, PoseSample to) =>
        Math.Sqrt(Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2) + Math.Pow(to.Z - from.Z, 2));
}
