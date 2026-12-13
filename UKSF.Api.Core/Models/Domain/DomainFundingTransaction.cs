using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace UKSF.Api.Core.Models.Domain;

public class DomainFundingTransaction : MongoObject
{
    public string TxnId { get; set; }
    public string ParentTxnId { get; set; }
    public string Status { get; set; }
    public string Currency { get; set; }
    public string PayerId { get; set; }

    [BsonRepresentation(BsonType.Decimal128)]
    public decimal Gross { get; set; }

    [BsonRepresentation(BsonType.Decimal128)]
    public decimal Fee { get; set; }

    public string LondonMonth { get; set; }
    public DateTime? PaidAtUtc { get; set; }
    public Dictionary<string, string> RawFields { get; set; }
}
