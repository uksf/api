using MongoDB.Bson.Serialization.Attributes;
using UKSF.Api.Core.Models;

namespace UKSF.Api.ArmaServer.Models;

public class PlayerPresence
{
    public string Uid { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateTime Connected { get; set; }
    public DateTime? Disconnected { get; set; }
}

public class HeadlessClientFps
{
    public string Name { get; set; } = string.Empty;
    public int Fps { get; set; }
}

public class MissionSession : MongoObject
{
    public string SessionId { get; set; } = string.Empty;
    public string Mission { get; set; } = string.Empty;
    public string Map { get; set; } = string.Empty;
    public string Server { get; set; }

    [BsonElement("firstBatchReceived")]
    public DateTime FirstEventReceived { get; set; }

    [BsonElement("lastBatchReceived")]
    public DateTime LastEventReceived { get; set; }

    public DateTime? MissionStarted { get; set; }
    public DateTime? MissionEnded { get; set; }
    public double? DurationSeconds { get; set; }

    public List<PlayerPresence> PlayerPresence { get; set; } = [];
    public int? LatestServerFps { get; set; }
    public List<HeadlessClientFps> LatestHeadlessFps { get; set; } = [];
}
