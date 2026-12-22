using MongoDB.Bson.Serialization.Attributes;

namespace UKSF.Api.ArmaServer.Models;

public class ServerLifecycleReport
{
    [BsonId]
    public int ApiPort { get; set; }

    public string Run { get; set; } = "";
    public DateTime RunAt { get; set; }
    public string Goal { get; set; } = "";
    public long GoalSequence { get; set; }
    public List<ServerLifecyclePhase> Phases { get; set; } = [];
    public List<ServerLifecycleProducer> Producers { get; set; } = [];
}

public class ServerLifecyclePhase
{
    public long Sequence { get; set; }
    public string Goal { get; set; } = "";
    public string Phase { get; set; } = "";
    public DateTime At { get; set; }
}

public class ServerLifecycleProducer
{
    public int Id { get; set; }
    public string Role { get; set; } = "";
    public string Seal { get; set; } = "";
    public long SealSequence { get; set; }
    public long? DepartedSequence { get; set; }
}
