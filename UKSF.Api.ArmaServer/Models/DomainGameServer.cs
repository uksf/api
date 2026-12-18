using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models;

namespace UKSF.Api.ArmaServer.Models;

public enum GameServerOption
{
    None,
    Singleton,
    Dcg
}

public enum StopPhase
{
    None = 0,
    Ending = 1,
    Saving = 2,
    Stopping = 3,
    Delivering = 4
}

public record TrackedProcess(int ProcessId, DateTime StartedAt, string BootId = null, long? StartTicks = null);

public class DomainGameServer : MongoObject
{
    public List<GameServerMod> Mods { get; set; } = [];

    [Secret]
    public string AdminPassword { get; set; }

    public int ApiPort { get; set; }

    public GameEnvironment Environment { get; set; }
    public List<TrackedProcess> HeadlessClients { get; set; } = [];
    public string HostName { get; set; }
    public string Name { get; set; }
    public int NumberHeadlessClients { get; set; }
    public int Order { get; set; } = 0;

    [Secret]
    public string Password { get; set; }

    public int Port { get; set; }
    public int? ProcessId { get; set; }
    public DateTime? ProcessStartedAt { get; set; }
    public string ProcessBootId { get; set; }
    public long? ProcessStartTicks { get; set; }
    public string ProfileName { get; set; }

    public int? VerifySignatures { get; set; }

    public int? AllowedFilePatching { get; set; }

    public List<GameServerMod> ServerMods { get; set; } = [];
    public GameServerOption ServerOption { get; set; }

    public string LaunchedBy { get; set; }

    public SaveReport LastSaveReport { get; set; }

    public string LifecycleGoal { get; set; }
    public DateTime? LifecycleGoalAt { get; set; }
    public string LifecyclePhase { get; set; }
    public DateTime? LifecyclePhaseAt { get; set; }
    public DateTime? LifecycleEpoch { get; set; }
    public List<ServerLifecyclePhase> LifecyclePhases { get; set; } = [];
    public List<ServerLifecycleProducer> LifecycleProducers { get; set; } = [];

    public GameServerStatus Status { get; set; } = new();

    [BsonIgnore]
    public List<RptLogSource> LogSources { get; set; } = [];

    [BsonIgnore]
    public TrackedProcess ServerProcess =>
        ProcessId is { } processId && ProcessStartedAt is { } startedAt ? new TrackedProcess(processId, startedAt, ProcessBootId, ProcessStartTicks) : null;
}

public class GameServerStatus
{
    public string Map { get; set; }
    public string MaxPlayers { get; set; }
    public string Mission { get; set; }
    public string ParsedUptime { get; set; }
    public List<string> Players { get; set; } = [];
    public bool Running { get; set; }
    public bool Launching { get; set; }
    public StopPhase StopPhase { get; set; }
    public DateTime? StopPhaseEnteredAt { get; set; }
    public DateTime? StopRequestedAt { get; set; }
    public DateTime? KillAllowedAt { get; set; }
    public float Uptime { get; set; }
    public int EntityCount { get; set; }
    public int AiCount { get; set; }
    public int HeadlessClientCount { get; set; }
    public DateTime LastEventReceived { get; set; }
    public DateTime? StartedAt { get; set; }
    public string CurrentMissionSessionId { get; set; }

    [BsonIgnore]
    public MissionAo Ao { get; set; }
}

public class SaveReport
{
    public string Event { get; set; }
    public string Outcome { get; set; }
    public DateTime ReportedAt { get; set; }
}
