using UKSF.Api.Core.Models;

namespace UKSF.Api.ArmaServer.Collector;

public sealed class CollectorEntry : MongoObject
{
    public string RunId { get; set; }
    public int ProducerId { get; set; }
    public int? SegNo { get; set; }
    public string Sha256 { get; set; }
    public long Bytes { get; set; }
    public DateTime ReceivedAt { get; set; }
}

public sealed class CollectorToken : MongoObject
{
    public string Hash { get; set; }
    public string RunId { get; set; }
    public int ProducerId { get; set; }
    public DateTime ExpiresAt { get; set; }
}

public sealed record CollectorReceipt(string RunId, int ProducerId, int? SegNo, string Sha256, string Receipt);

public sealed record CollectorProducerRequest(int ProducerId);

public sealed record CollectorTokenResponse(string Token);

public interface ICollectorIndex
{
    Task<CollectorEntry> Get(string runId, int producerId, int? segNo);
    Task<CollectorEntry> Insert(CollectorEntry entry);
    Task SaveToken(CollectorToken token);
    Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now);
}
