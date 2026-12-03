namespace UKSF.Api.ArmaServer.ResourceMonitor;

public record TickResult(ResourceSample Fast, ResourceSample Slow, bool StoreFast, List<ResourceEvent> Events, List<ResourceRun> Runs)
{
    public ResourceSample Live => Fast ?? Slow;
}

public class ResourceCollector(Func<DateTime, RawSnapshot> read, Func<IReadOnlyList<ManagedServer>> managed, RunTracker runs)
{
    public const int FastInterval = 2;
    public const int SlowInterval = 30;
    public static readonly TimeSpan RecordTail = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan SlowTolerance = TimeSpan.FromSeconds(1);

    private readonly ArmaClassifier _classifier = new();
    private readonly RuleEngine _rules = new();
    private RawSnapshot _previousFast;
    private RawSnapshot _previousSlow;
    private DateTime? _lastSlow;
    private DateTime? _recordUntil;
    private bool _armaRunning;

    public RuleEngine Rules => _rules;

    public TickResult Tick(DateTime now, bool watched)
    {
        var slowDue = _lastSlow is null || now - _lastSlow >= TimeSpan.FromSeconds(SlowInterval) - SlowTolerance;
        var servers = managed();
        if (!slowDue && !watched && !Recording(now) && servers.Count == 0)
        {
            _previousFast = null;
            return null;
        }

        var raw = read(now);
        var arma = _classifier.Classify(raw.Processes.Values, servers);
        _armaRunning = arma.Count > 0;
        if (arma.Any(instance => instance.Managed))
        {
            _recordUntil = now + RecordTail;
        }

        ResourceSample fast = null;
        ResourceSample slow = null;
        if (watched || Recording(now))
        {
            fast = SampleBuilder.Build(_previousFast, raw, arma, FastInterval);
            _previousFast = raw;
        }
        else
        {
            _previousFast = null;
        }

        if (slowDue)
        {
            slow = SampleBuilder.Build(_previousSlow, raw, arma, SlowInterval);
            _previousSlow = raw;
            _lastSlow = now;
        }

        var evaluated = fast ?? slow;
        if (evaluated is null)
        {
            return null;
        }

        var events = _rules.Evaluate(evaluated);
        if (fast is not null && slow is not null)
        {
            slow.Alerts = fast.Alerts;
        }

        var changedRuns = runs?.Update(now, evaluated.Arma) ?? [];
        return new TickResult(fast, slow, fast is not null && Recording(now), events, changedRuns);
    }

    private bool Recording(DateTime now) => _armaRunning || _recordUntil is { } until && now <= until;
}
