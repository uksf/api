using MongoDB.Bson;

namespace UKSF.Api.ArmaServer.ResourceMonitor;

public static class RunKinds
{
    public const string Op = "op";
    public const string Untracked = "untracked";
}

public class ResourceRun
{
    public string Id { get; set; }
    public string Kind { get; set; }
    public string RunKey { get; set; }
    public string Label { get; set; }
    public DateTime Start { get; set; }
    public DateTime? End { get; set; }
    public List<string> Instances { get; set; } = [];
    public DateTime LastArma { get; set; }
    public DateTime LastSeen { get; set; }
    public DateTime ExpireAt { get; set; }
}

public class RunTracker
{
    public static readonly TimeSpan Tail = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan Retention = TimeSpan.FromDays(14);
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeZoneInfo Uk = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");

    private readonly Dictionary<string, ResourceRun> _open = [];
    private readonly Dictionary<string, ResourceRun> _ended = [];

    public RunTracker(IEnumerable<ResourceRun> openOrRecent)
    {
        foreach (var run in openOrRecent.OrderBy(run => run.Start))
        {
            (run.End is null ? _open : _ended)[run.RunKey] = run;
        }
    }

    public IReadOnlyCollection<ResourceRun> Open => _open.Values;

    public List<ResourceRun> Update(DateTime at, IReadOnlyList<ArmaSample> arma)
    {
        HashSet<ResourceRun> changed = [];
        foreach (var group in arma.GroupBy(instance => instance.Managed ? ArmaClassifier.OpRunKey : instance.Run))
        {
            var run = Present(group.Key, at, group.First().Managed, changed);
            var names = group.Key == ArmaClassifier.OpRunKey
                ? group.Where(instance => instance.Role == ArmaRoles.Server).Select(instance => instance.Label)
                : group.Select(instance => instance.Label);
            var added = names.Except(run.Instances).ToList();
            if (added.Count > 0)
            {
                run.Instances.AddRange(added);
                run.Label = Label(run);
                changed.Add(run);
            }

            run.LastArma = at;
        }

        var present = arma.Select(instance => instance.Managed ? ArmaClassifier.OpRunKey : instance.Run).ToHashSet();
        foreach (var run in _open.Values.Where(run => !present.Contains(run.RunKey)).ToList())
        {
            var end = run.Kind == RunKinds.Op ? run.LastArma + Tail : run.LastArma;
            if (at < end)
            {
                continue;
            }

            run.End = end;
            _open.Remove(run.RunKey);
            _ended[run.RunKey] = run;
            changed.Add(run);
        }

        foreach (var run in _open.Values.Where(run => at - run.LastSeen >= RefreshEvery))
        {
            changed.Add(run);
        }

        foreach (var run in changed)
        {
            run.LastSeen = at;
            run.ExpireAt = at + Retention;
        }

        foreach (var key in _ended.Where(entry => at - entry.Value.End > Tail).Select(entry => entry.Key).ToList())
        {
            _ended.Remove(key);
        }

        return changed.ToList();
    }

    private ResourceRun Present(string runKey, DateTime at, bool managed, HashSet<ResourceRun> changed)
    {
        if (_open.TryGetValue(runKey, out var run))
        {
            return run;
        }

        if (_ended.Remove(runKey, out run) && at - run.End <= Tail)
        {
            run.End = null;
        }
        else
        {
            run = new ResourceRun
            {
                Id = ObjectId.GenerateNewId().ToString(),
                Kind = managed ? RunKinds.Op : RunKinds.Untracked,
                RunKey = runKey,
                Start = at
            };
            run.Label = Label(run);
        }

        _open[runKey] = run;
        changed.Add(run);
        return run;
    }

    private static string Label(ResourceRun run)
    {
        var names = string.Join(", ", run.Instances);
        return run.Kind == RunKinds.Op
            ? $"Op {TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(run.Start, DateTimeKind.Utc), Uk):ddd dd MMM HH:mm}: {names}"
            : $"untracked Arma: {ArmaClassifier.RunName(run.RunKey)}: {names}";
    }
}
