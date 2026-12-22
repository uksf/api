using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal static class TelemetryFps
{
    public static void Apply(TelemetryStatistics stats)
    {
        var players = PlayerProducers(stats.Run.Rows);
        var samples = new Dictionary<string, List<(double Fps, double FpsMin)>>();
        foreach (var row in stats.Run.Rows)
        {
            if (row.Kind != 36 || row.Fields.Length == 0 || !players.TryGetValue(row.Producer, out var uid))
            {
                continue;
            }

            if (!samples.TryGetValue(uid, out var list))
            {
                samples[uid] = list = [];
            }

            list.Add((row.Number(0), row.Number(1)));
        }

        foreach (var (uid, list) in samples)
        {
            var player = stats.Player(uid);
            var fps = list.Select(sample => sample.Fps).ToList();
            fps.Sort();
            var p1Index = Math.Max(0, (int)Math.Ceiling(fps.Count * 0.01) - 1);
            player.FpsAverage = fps.Average();
            player.FpsP1 = Whole(fps[p1Index]);
            player.FpsMax = Whole(fps[^1]);
            player.FpsMin = Whole(list.Min(sample => sample.FpsMin));
        }
    }

    private static Dictionary<int, string> PlayerProducers(IEnumerable<TelemetryRow> rows)
    {
        var players = new Dictionary<int, string>();
        foreach (var row in rows)
        {
            if (row.Kind != 26 || row.Producer != 1)
            {
                continue;
            }

            var producer = (int)row.Number(0);
            var uid = row.Text(2);
            var role = row.Text(4);
            if (producer == 1 || uid.Length == 0 || uid.StartsWith("HC", StringComparison.Ordinal) || role is "server" or "headless")
            {
                continue;
            }

            players[producer] = uid;
        }

        return players;
    }

    private static int Whole(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
}
