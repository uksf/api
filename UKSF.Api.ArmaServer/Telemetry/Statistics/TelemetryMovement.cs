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
        var samples = statistics.Run.Samples;
        samples.Sort(Compare);
        var index = 0;
        while (index < samples.Count)
        {
            var entity = samples[index].Entity;
            var end = index;
            while (end < samples.Count && samples[end].Entity == entity) end++;
            Walk(statistics, samples, index, end);
            index = end;
        }

        var run = statistics.Run;
        foreach (var status in run.Rows.Where(x => x.Kind == 33).GroupBy(x => x.Id(0)))
        {
            var fuel = status.ToList();
            for (var sample = 1; sample < fuel.Count; sample++)
            {
                var previous = fuel[sample - 1];
                var used = previous.Number(1) - fuel[sample].Number(1);
                if (used <= 0 ||
                    !double.TryParse(run.ClassExtra(status.Key, previous.Time), NumberStyles.Float, CultureInfo.InvariantCulture, out var capacity) ||
                    capacity <= 0) continue;
                foreach (var seat in run.Seats.Where(x => x.Vehicle == status.Key && x.From <= previous.Time && previous.Time < x.To))
                    if (statistics.Player(run.Uid(seat.Unit, previous.Time)) is { } stats)
                        stats.TotalFuelLitres += used * capacity;
            }
        }
    }

    private static void Walk(TelemetryStatistics statistics, List<PoseSample> samples, int from, int to)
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
            if (previous is { } prior) Step(statistics, prior, sample);
            previous = sample;
        }
    }

    private static void Step(TelemetryStatistics statistics, PoseSample from, PoseSample to)
    {
        var run = statistics.Run;
        var name = run.NameOf(to.Entity);
        var metres = Distance(from, to);
        if (run.Men.Contains(name) &&
            !run.Seats.Any(x => x.Unit == name && x.From < to.Time && x.To > from.Time) &&
            metres <= TeleportStep &&
            statistics.Player(run.Uid(name, to.Time)) is { } onFoot) onFoot.DistanceOnFoot += metres;

        foreach (var seat in run.Seats.Where(x => x.Vehicle == name && from.Time >= x.From && from.Time <= x.To && to.Time >= x.From && to.Time <= x.To))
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
