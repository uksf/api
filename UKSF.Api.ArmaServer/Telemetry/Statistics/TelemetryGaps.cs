using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal static class TelemetryGaps
{
    private const int ServerProducer = 1;

    public static List<StatisticsGap> Find(TelemetryRun run)
    {
        var gaps = new List<StatisticsGap>();
        var producers = run.Rows.Select(x => x.Producer).ToHashSet();
        var server = run.Rows.Where(x => x.Producer == ServerProducer).ToList();
        if (server.Count == 0) gaps.Add(new StatisticsGap { Reason = "server-missing", Producer = ServerProducer });
        else if (server.All(x => x.Kind != 20))
            gaps.Add(
                new StatisticsGap
                {
                    Reason = "run-end-missing",
                    Producer = ServerProducer,
                    From = Time(server[^1].Time)
                }
            );

        foreach (var joined in server.Where(x => x.Kind == 26))
        {
            var producer = (int)joined.Number(0);
            if (producer == ServerProducer || producers.Contains(producer)) continue;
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
