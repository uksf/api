using UKSF.Api.Core.Models;

namespace UKSF.Api.ArmaServer.Models;

public class MissionStats : MongoObject
{
    public string MissionSessionId { get; set; } = string.Empty;
    public int VehiclesDestroyed { get; set; }
    public Dictionary<string, int> KillsByMethod { get; set; } = new();
    public Dictionary<string, CasualtyStats> CasualtiesBySide { get; set; } = new();
    public List<StatisticsGap> Gaps { get; set; } = [];
    public string TelemetryRun { get; set; }
    public int TelemetrySegments { get; set; }
}

public class CasualtyStats
{
    public int Killed { get; set; }
    public int Wounded { get; set; }
    public int Unconscious { get; set; }
}

public class StatisticsGap
{
    public string Reason { get; set; } = string.Empty;
    public int Producer { get; set; }
    public string Area { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public int? SegmentFrom { get; set; }
    public int? SegmentTo { get; set; }
}
