namespace UKSF.Api.ArmaServer.ResourceMonitor;

public class HistorySeries
{
    public string Label { get; set; }
    public string Unit { get; set; }
    public List<int?> Avg { get; set; } = [];
    public List<int?> Min { get; set; } = [];
    public List<int?> Max { get; set; } = [];
}

public class ResourceHistory
{
    public List<long> Times { get; set; } = [];
    public Dictionary<string, HistorySeries> Series { get; set; } = [];
    public bool Downsampled { get; set; }

    public const int MaxBuckets = 2000;

    public static List<ResourceSample> Merge(IReadOnlyList<ResourceSample> fast, IReadOnlyList<ResourceSample> slow)
    {
        var fastTimes = fast.Select(sample => sample.At).ToList();
        var covered = slow.Where(sample =>
                              {
                                  var index = fastTimes.BinarySearch(sample.At);
                                  index = index < 0 ? ~index : index;
                                  return Near(fastTimes, index, sample.At) || Near(fastTimes, index - 1, sample.At);
                              }
                          )
                          .ToHashSet();
        return fast.Concat(slow.Where(sample => !covered.Contains(sample))).OrderBy(sample => sample.At).ToList();
    }

    public static ResourceHistory Build(IReadOnlyList<ResourceSample> samples, DateTime from, DateTime to, int maxBuckets = MaxBuckets)
    {
        var history = new ResourceHistory();
        if (samples.Count == 0)
        {
            return history;
        }

        var points = samples.Select(sample => (sample, values: Flatten(sample, history.Series))).ToList();
        List<(DateTime At, List<Dictionary<string, int?>> Values)> rows = [];
        if (samples.Count <= maxBuckets)
        {
            for (var index = 0; index < points.Count; index++)
            {
                if (index > 0 && points[index].sample.At - points[index - 1].sample.At > TimeSpan.FromSeconds(points[index].sample.Interval * 2.5))
                {
                    rows.Add((points[index - 1].sample.At.AddSeconds(points[index - 1].sample.Interval), []));
                }

                rows.Add((points[index].sample.At, [points[index].values]));
            }
        }
        else
        {
            history.Downsampled = true;
            var width = (to - from) / maxBuckets;
            var buckets = points.GroupBy(point => (int)Math.Min(maxBuckets - 1, Math.Max(0, (point.sample.At - from) / width)))
                                .ToDictionary(group => group.Key);
            var first = buckets.Keys.Min();
            var last = buckets.Keys.Max();
            for (var bucket = first; bucket <= last; bucket++)
            {
                rows.Add((from + width * bucket, buckets.TryGetValue(bucket, out var group) ? group.Select(point => point.values).ToList() : []));
            }
        }

        foreach (var (at, values) in rows)
        {
            history.Times.Add(new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).ToUnixTimeMilliseconds());
            foreach (var (key, series) in history.Series)
            {
                var present = values.Select(value => value.GetValueOrDefault(key)).Where(value => value is not null).Select(value => value.Value).ToList();
                series.Avg.Add(present.Count == 0 ? null : (int)Math.Round(present.Average()));
                series.Min.Add(present.Count == 0 ? null : present.Min());
                series.Max.Add(present.Count == 0 ? null : present.Max());
            }
        }

        return history;
    }

    private static bool Near(List<DateTime> times, int index, DateTime at) =>
        index >= 0 && index < times.Count && (times[index] - at).Duration() <= TimeSpan.FromSeconds(ResourceCollector.SlowInterval);

    private static Dictionary<string, int?> Flatten(ResourceSample sample, Dictionary<string, HistorySeries> series)
    {
        Dictionary<string, int?> values = [];

        void Add(string key, string label, string unit, int? value)
        {
            if (!series.ContainsKey(key))
            {
                series[key] = new HistorySeries { Label = label, Unit = unit };
            }

            values[key] = value;
        }

        var host = sample.Host;
        Add("host.cpu", "Host CPU", "%", host.Cpu is { } cpu && host.Cpus > 0 ? cpu / host.Cpus : null);
        Add("host.memory", "Memory used", "MiB", host.MemTotalMiB - host.MemAvailableMiB);
        Add("host.swap", "Swap used", "MiB", host.SwapUsedMiB);
        Add("psi.cpu", "CPU pressure", "psi", host.PsiCpu);
        Add("psi.memory", "Memory pressure", "psi", host.PsiMemory);
        Add("psi.io", "IO pressure", "psi", host.PsiIo);
        Add("temp.tctl", "CPU temperature", "decidegrees", host.Tctl);
        foreach (var disk in host.Disks)
        {
            Add($"disk.{disk.Mount}.read", $"{disk.Mount} read", "KiB/s", disk.ReadKiBs);
            Add($"disk.{disk.Mount}.write", $"{disk.Mount} write", "KiB/s", disk.WriteKiBs);
            Add($"disk.{disk.Mount}.free", $"{disk.Mount} free", "MiB", disk.FreeMiB);
            Add($"disk.{disk.Mount}.temp", $"{disk.Mount} temperature", "decidegrees", disk.Temp);
        }

        foreach (var net in host.Nets)
        {
            Add($"net.{net.Name}.rx", $"{net.Name} in", "KiB/s", net.RxKiBs);
            Add($"net.{net.Name}.tx", $"{net.Name} out", "KiB/s", net.TxKiBs);
        }

        foreach (var group in sample.Groups.Where(group => !group.Stopped))
        {
            Add($"group.{group.Name}.cpu", $"{group.Name} CPU", "centicores", group.Cpu);
            Add($"group.{group.Name}.memory", $"{group.Name} memory", "MiB", group.MemMiB);
        }

        foreach (var arma in sample.Arma)
        {
            Add($"arma.{arma.Series}.cpu", $"{arma.Label} CPU", "centicores", arma.Cpu);
            Add($"arma.{arma.Series}.main", $"{arma.Label} main thread", "%", arma.MainThread);
            Add($"arma.{arma.Series}.memory", $"{arma.Label} memory", "MiB", arma.RssMiB);
            if (arma.Role == ArmaRoles.Server)
            {
                Add($"arma.{arma.Series}.players", $"{arma.Label} players", "players", arma.Players);
            }
        }

        return values;
    }
}
