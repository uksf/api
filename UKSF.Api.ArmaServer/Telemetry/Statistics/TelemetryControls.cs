namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

internal static class TelemetryControls
{
    public static List<TelemetryControl> Read(IEnumerable<TelemetryRow> rows)
    {
        var controls = new List<TelemetryControl>();
        var channels = new Dictionary<(string Player, bool Zeus), OpenControl>();
        foreach (var row in rows)
        {
            if (row.Kind != 28) continue;
            var player = row.Id(0);
            var controlled = row.Id(1);
            var mode = (int)row.Number(2);
            if (mode <= 0)
            {
                CloseNamed(controls, channels, player, controlled, row.Time, row.Rtt);
                continue;
            }

            var key = (player, mode == TelemetryRun.ControlMode);
            if (channels.TryGetValue(key, out var open) && (open.Controlled != controlled || open.Mode != mode))
            {
                controls.Add(Closed(player, open, row.Time, row.Rtt));
                channels.Remove(key);
            }

            if (!channels.ContainsKey(key)) channels[key] = new OpenControl(controlled, mode, row.Time, row.Rtt);
        }

        foreach (var ((player, _), open) in channels)
            controls.Add(new TelemetryControl(player, open.Controlled, open.Mode, open.From, long.MaxValue, open.Rtt));
        return controls;
    }

    private static void CloseNamed(
        List<TelemetryControl> controls,
        Dictionary<(string Player, bool Zeus), OpenControl> channels,
        string player,
        string controlled,
        long time,
        int rtt
    )
    {
        foreach (var zeus in new[] { true, false })
        {
            var key = (player, zeus);
            if (!channels.TryGetValue(key, out var open) || open.Controlled != controlled) continue;
            controls.Add(Closed(player, open, time, rtt));
            channels.Remove(key);
        }
    }

    private static TelemetryControl Closed(string player, OpenControl open, long time, int rtt) =>
        new(player, open.Controlled, open.Mode, open.From, time, open.Rtt + rtt);

    private sealed record OpenControl(string Controlled, int Mode, long From, int Rtt);
}
