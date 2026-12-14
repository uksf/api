using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System.Text.Json.Serialization;

namespace UKSF.Api.Core.Models.Domain;

public enum ReviewState
{
    Approved,
    Rejected,
    Pending,
    Error
}

public static class CommandRequestType
{
    public const string AuxiliaryTransfer = "Auxiliary Transfer";
    public const string Demotion = "Demotion";
    public const string Discharge = "Discharge";
    public const string Role = "Role";
    public const string Loa = "Loa";
    public const string Promotion = "Promotion";
    public const string ReinstateMember = "Reinstate Member";
    public const string SecondaryTransfer = "Secondary Transfer";
    public const string Transfer = "Transfer";
    public const string UnitRemoval = "Unit Removal";
    public const string ChainOfCommandPosition = "Chain of Command Position";
    public const string MedicAttachment = "Medic Attachment";
}

public class DomainCommandRequest : MongoObject
{
    public DateTime DateCreated { get; set; } = DateTime.UtcNow;
    public string DisplayFrom { get; set; }
    public string DisplayRecipient { get; set; }
    public string DisplayRequester { get; set; }
    public string DisplayValue { get; set; }
    public string Reason { get; set; }

    [BsonRepresentation(BsonType.ObjectId)]
    public string Recipient { get; set; }

    [BsonRepresentation(BsonType.ObjectId)]
    public string Requester { get; set; }

    public Dictionary<string, ReviewState> Reviews { get; set; } = new();

    public ReviewState? OverriddenState { get; set; }

    [JsonIgnore]
    public ReviewState? Outcome { get; set; }

    [BsonRepresentation(BsonType.ObjectId)]
    public string OverriddenBy { get; set; }

    public string SecondaryValue { get; set; }
    public string Type { get; set; }
    public string Value { get; set; }
}
