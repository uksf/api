using System.Text.Json.Serialization;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace UKSF.Api.ArmaServer.ResourceMonitor;

public class ResourceRunSummary
{
    public const int BusyHostCpuPercent = 90;

    [BsonId, BsonRepresentation(BsonType.ObjectId)]
    public string RunId { get; set; }

    public DateTime? RunEnd { get; set; }
    public int Samples { get; set; }
    public int? PeakPlayers { get; set; }
    public int? AvgHostCpuPercent { get; set; }
    public int? AvgHostMemoryMiB { get; set; }
    public int? AvgArmaCpuCentiCores { get; set; }
    public int? AvgArmaMemoryMiB { get; set; }
    public int? BusyHostCpuSeconds { get; set; }
    public int? RedAlerts { get; set; }
    public int? AmberAlerts { get; set; }
    public bool Partial { get; set; }

    [BsonIgnore]
    public bool Pending { get; set; }

    [BsonIgnore]
    public string Mission { get; set; }

    [JsonIgnore]
    public DateTime ExpireAt { get; set; }

    public static ResourceRunSummary PendingFor(ResourceRun run) =>
        new()
        {
            RunId = run.Id,
            RunEnd = run.End,
            Pending = true
        };

    public static ResourceRunSummary Summarise(ResourceRun run, IReadOnlyList<ResourceSample> samples, IReadOnlyList<ResourceEvent> alerts)
    {
        var inRun = samples.Where(sample => sample.At >= run.Start && (run.End is null || sample.At <= run.End)).ToList();
        var arma = inRun.Select(sample => sample.Arma.Where(instance => RunKeyOf(instance) == run.RunKey).ToList()).Where(group => group.Count > 0).ToList();
        return new ResourceRunSummary
        {
            RunId = run.Id,
            RunEnd = run.End,
            ExpireAt = run.ExpireAt,
            Samples = inRun.Count,
            PeakPlayers = arma.Max(group => SumOrNull(group.Where(instance => instance.Role == ArmaRoles.Server).Select(instance => instance.Players))),
            AvgHostCpuPercent = Average(inRun.Select(HostCpuPercent)),
            AvgHostMemoryMiB = Average(
                inRun.Select(sample => sample.Host.MemTotalMiB > 0 ? sample.Host.MemTotalMiB - sample.Host.MemAvailableMiB : (double?)null)
            ),
            AvgArmaCpuCentiCores = Average(arma.Select(group => (double?)SumOrNull(group.Select(instance => instance.Cpu)))),
            AvgArmaMemoryMiB = Average(arma.Select(group => (double?)group.Sum(instance => instance.RssMiB))),
            BusyHostCpuSeconds =
                SumOrNull(inRun.Select(sample => HostCpuPercent(sample) is { } percent ? percent > BusyHostCpuPercent ? sample.Interval : 0 : (int?)null)),
            RedAlerts = alerts.Count(alert => alert.Level == AlertLevels.Red),
            AmberAlerts = alerts.Count(alert => alert.Level == AlertLevels.Amber)
        };
    }

    private static double? HostCpuPercent(ResourceSample sample) => sample.Host.Cpu is { } cpu && sample.Host.Cpus > 0 ? (double)cpu / sample.Host.Cpus : null;

    private static string RunKeyOf(ArmaSample instance) => instance.Managed ? ArmaClassifier.OpRunKey : instance.Run;

    private static int? Average(IEnumerable<double?> values) => values.Average() is { } average ? (int)Math.Round(average) : null;

    private static int? SumOrNull(IEnumerable<int?> values)
    {
        var present = values.Where(value => value is not null).ToList();
        return present.Count == 0 ? null : present.Sum();
    }
}
