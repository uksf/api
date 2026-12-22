using UKSF.Api.Core.Models;

namespace UKSF.Api.ArmaServer.Telemetry;

public sealed class TelemetryEntry : MongoObject
{
    public string RunId { get; set; }
    public int ProducerId { get; set; }
    public int SegNo { get; set; }
    public string Sha256 { get; set; }
    public long Bytes { get; set; }
    public DateTime ReceivedAt { get; set; }
}

public sealed class TelemetryToken : MongoObject
{
    public string Hash { get; set; }
    public string RunId { get; set; }
    public int ProducerId { get; set; }
    public DateTime ExpiresAt { get; set; }
}

public sealed record TelemetryReceipt(string Run, int Producer, int SegNo, string Sha256, string Status);

public sealed record TelemetryProducerRequest(int ProducerId);

public sealed record TelemetryTokenResponse(string Token, string UploadUrl);

public sealed record TelemetryInsertResult(string Outcome, TelemetryEntry Entry);

public interface ITelemetryIndex
{
    Task<TelemetryEntry> Get(string runId, int producerId, int segNo, CancellationToken cancellationToken = default);
    Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo, CancellationToken cancellationToken = default);
    Task<TelemetryInsertResult> Insert(TelemetryEntry entry, CancellationToken cancellationToken = default);
    Task SaveToken(TelemetryToken token);
    Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now);
}
