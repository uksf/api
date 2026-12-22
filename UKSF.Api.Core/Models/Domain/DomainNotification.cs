using System.Text.Json.Serialization;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace UKSF.Api.Core.Models.Domain;

public class DomainNotification : MongoObject
{
    public string Actor { get; set; }
    public NotificationChange Change { get; set; }
    public string Detail { get; set; }
    public string Icon { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    [BsonRepresentation(BsonType.String)]
    public NotificationKind? Kind { get; set; }

    public string Link { get; set; }
    public string Message { get; set; }
    public string Quote { get; set; }
    public string Subject { get; set; }

    [BsonRepresentation(BsonType.ObjectId)]
    public string Owner { get; set; }

    public bool Read { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
