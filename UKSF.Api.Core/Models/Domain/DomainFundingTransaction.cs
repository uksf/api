using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace UKSF.Api.Core.Models.Domain;

public class DomainFundingTransaction : MongoObject
{
    [BsonElement("txnId")]
    public string TxnId { get; set; }

    [BsonElement("parentTxnId")]
    public string ParentTxnId { get; set; }

    [BsonElement("status")]
    public string Status { get; set; }

    [BsonElement("currency")]
    public string Currency { get; set; }

    [BsonElement("payerId")]
    public string PayerId { get; set; }

    [BsonElement("gross")]
    [BsonRepresentation(BsonType.Decimal128)]
    public decimal Gross { get; set; }

    [BsonElement("fee")]
    [BsonRepresentation(BsonType.Decimal128)]
    public decimal Fee { get; set; }

    [BsonElement("londonMonth")]
    public string LondonMonth { get; set; }

    [BsonElement("paidAtUtc")]
    public DateTime? PaidAtUtc { get; set; }
}
