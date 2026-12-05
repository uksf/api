namespace UKSF.Api.ArmaServer.ResourceMonitor;

public class WindowHistory
{
    private readonly Dictionary<string, DateTime> _firstSeen = [];
    private readonly Dictionary<string, Queue<(DateTime At, int Value)>> _series = [];
    private readonly Dictionary<string, List<(DateTime Minute, int Low)>> _floors = [];
    private HashSet<string> _touched = [];

    public int? Growth(string key, DateTime at, int value, TimeSpan window)
    {
        _touched.Add(key);
        if (!_series.TryGetValue(key, out var history))
        {
            history = new Queue<(DateTime, int)>();
            _series[key] = history;
        }

        history.Enqueue((at, value));
        while (history.Count > 1 && history.ElementAt(1).At <= at - window)
        {
            history.Dequeue();
        }

        var oldest = history.Peek();
        return oldest.At <= at - window ? value - oldest.Value : null;
    }

    public int? FloorGrowth(string key, DateTime at, int value, TimeSpan window, TimeSpan edge, TimeSpan warmUp)
    {
        _touched.Add(key);
        _firstSeen.TryAdd(key, at);
        if (at - _firstSeen[key] < warmUp)
        {
            return null;
        }

        if (!_floors.TryGetValue(key, out var minutes))
        {
            minutes = [];
            _floors[key] = minutes;
        }

        var minute = new DateTime(at.Ticks - at.Ticks % TimeSpan.TicksPerMinute, at.Kind);
        if (minutes.Count > 0 && minutes[^1].Minute == minute)
        {
            minutes[^1] = (minute, Math.Min(minutes[^1].Low, value));
        }
        else
        {
            minutes.Add((minute, value));
        }

        minutes.RemoveAll(entry => entry.Minute <= minute - window);
        var first = minutes[0].Minute;
        if (first > minute - window + edge)
        {
            return null;
        }

        var early = minutes.Where(entry => entry.Minute < first + edge).Min(entry => entry.Low);
        var late = minutes.Where(entry => entry.Minute > minute - edge).Min(entry => entry.Low);
        return late - early;
    }

    public void Prune()
    {
        foreach (var key in _series.Keys.Concat(_floors.Keys).Concat(_firstSeen.Keys).Except(_touched).ToList())
        {
            _firstSeen.Remove(key);
            _series.Remove(key);
            _floors.Remove(key);
        }

        _touched = [];
    }
}
