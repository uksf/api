using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal static class TelemetryGaps
{
    private const int ServerProducer = 1;

    public static List<StatisticsGap> Find(TelemetryRun run, IReadOnlyList<(int Producer, int SegNo)> coverage)
    {
        var gaps = new List<StatisticsGap>();
        var server = run.Rows.Where(x => x.Producer == ServerProducer).ToList();
        if (!run.SawServer) gaps.Add(new StatisticsGap { Reason = "server-missing", Producer = ServerProducer });
        else if (!run.ServerEnded)
            gaps.Add(
                new StatisticsGap
                {
                    Reason = "run-end-missing",
                    Producer = ServerProducer,
                    From = Time(run.LastServerTime)
                }
            );

        foreach (var joined in server.Where(x => x.Kind == 26))
        {
            var producer = (int)joined.Number(0);
            if (producer == ServerProducer) continue;
            var numbers = coverage.Where(x => x.Producer == producer).Select(x => x.SegNo).Distinct().Order().ToList();
            if (numbers.Count > 1)
            {
                for (var number = numbers[0]; number <= numbers[^1]; number++)
                {
                    if (numbers.Contains(number)) continue;
                    gaps.Add(new StatisticsGap { Reason = "segment-missing", Producer = producer });
                }
            }

            if (run.Producers.Contains(producer)) continue;
            var left = server.FirstOrDefault(x => x.Kind == 27 && (int)x.Number(0) == producer && x.Time >= joined.Time);
            gaps.Add(
                new StatisticsGap
                {
                    Reason = "producer-missing",
                    Producer = producer,
                    From = Time(joined.Time),
                    To = left is null ? null : Time(left.Time)
                }
            );
        }

        var off = new Dictionary<string, long>();
        foreach (var area in server.Where(x => x.Kind == 42))
        {
            if (area.Text(1) == "0")
            {
                off.TryAdd(area.Text(0), area.Time);
                continue;
            }

            if (off.Remove(area.Text(0), out var from))
                gaps.Add(
                    new StatisticsGap
                    {
                        Reason = "area-off",
                        Producer = ServerProducer,
                        Area = area.Text(0),
                        From = Time(from),
                        To = Time(area.Time)
                    }
                );
        }

        foreach (var (area, from) in off)
            gaps.Add(
                new StatisticsGap
                {
                    Reason = "area-off",
                    Producer = ServerProducer,
                    Area = area,
                    From = Time(from)
                }
            );
        return gaps;
    }

    private static DateTime Time(long milliseconds) => DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime;
}
