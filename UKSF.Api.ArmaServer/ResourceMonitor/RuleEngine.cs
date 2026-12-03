using MongoDB.Bson;

namespace UKSF.Api.ArmaServer.ResourceMonitor;

public class ResourceEvent
{
    public string Id { get; set; }
    public string Rule { get; set; }
    public string Target { get; set; }
    public string Label { get; set; }
    public string Level { get; set; }
    public DateTime Start { get; set; }
    public DateTime? End { get; set; }
    public int? Peak { get; set; }
    public string Detail { get; set; }
    public DateTime LastSeen { get; set; }
}

public class RuleEngine
{
    private static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HoldTolerance = TimeSpan.FromMilliseconds(500);

    private readonly Dictionary<string, DateTime> _overSince = [];
    private readonly Dictionary<string, ResourceEvent> _open = [];
    private readonly Dictionary<string, ResourceEvent> _closed = [];
    private readonly WindowHistory _windows = new();
    private DateTime? _lastAt;
    private int _lastInterval;

    public IReadOnlyCollection<ResourceEvent> Open => _open.Values;

    public List<ResourceEvent> Evaluate(ResourceSample sample)
    {
        HashSet<ResourceEvent> changed = [];
        if (_lastAt is { } last && sample.At - last > TimeSpan.FromSeconds(Math.Max(_lastInterval, sample.Interval) * 2 + 1))
        {
            changed.UnionWith(CloseAll(last));
        }

        foreach (var check in RuleChecks.For(sample, _windows))
        {
            if (check.Level is null)
            {
                _overSince.Remove(check.Key);
                if (_open.Remove(check.Key, out var ended))
                {
                    ended.End = sample.At;
                    ended.LastSeen = sample.At;
                    _closed[check.Key] = ended;
                    changed.Add(ended);
                }

                continue;
            }

            var since = _overSince.TryGetValue(check.Key, out var existing) ? existing : _overSince[check.Key] = sample.At;
            if (sample.At - since + TimeSpan.FromSeconds(sample.Interval) + HoldTolerance < TimeSpan.FromSeconds(check.HoldSeconds) &&
                !_open.ContainsKey(check.Key))
            {
                continue;
            }

            changed.Add(Fire(check, since, sample.At));
        }

        _windows.Prune();
        foreach (var key in _closed.Where(entry => sample.At - entry.Value.End > MergeWindow).Select(entry => entry.Key).ToList())
        {
            _closed.Remove(key);
        }

        _lastAt = sample.At;
        _lastInterval = sample.Interval;
        sample.Alerts = _open.Values.Select(open => new ActiveAlert
                                 {
                                     Rule = open.Rule,
                                     Target = open.Label,
                                     Level = open.Level,
                                     Detail = open.Detail
                                 }
                             )
                             .ToList();
        return changed.ToList();
    }

    public List<ResourceEvent> CloseAll(DateTime at)
    {
        _overSince.Clear();
        var closed = _open.Values.ToList();
        foreach (var open in closed)
        {
            open.End = at;
            open.LastSeen = at;
        }

        _open.Clear();
        _closed.Clear();
        return closed;
    }

    private ResourceEvent Fire(RuleCheck check, DateTime since, DateTime at)
    {
        if (!_open.TryGetValue(check.Key, out var current))
        {
            if (_closed.Remove(check.Key, out current) && at - current.End <= MergeWindow)
            {
                current.End = null;
            }
            else
            {
                current = new ResourceEvent
                {
                    Id = ObjectId.GenerateNewId().ToString(),
                    Rule = check.Rule,
                    Target = check.Target,
                    Label = check.Label,
                    Level = check.Level,
                    Start = since,
                    Peak = check.Value
                };
            }

            _open[check.Key] = current;
        }

        if (AlertLevels.Rank(check.Level) > AlertLevels.Rank(current.Level))
        {
            current.Level = check.Level;
        }

        if (check.Value is { } value)
        {
            current.Peak = current.Peak is not { } peak ? value :
                Rules.LowerIsWorse.Contains(check.Rule) ? Math.Min(peak, value) : Math.Max(peak, value);
        }

        current.Detail = check.Detail ?? current.Detail;
        current.LastSeen = at;
        return current;
    }
}
