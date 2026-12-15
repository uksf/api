using System.Text.Json.Serialization;

namespace UKSF.Api.Core.Models.Domain;

public class DomainTrainingCategory : MongoObject
{
    public string Name { get; set; }

    [JsonIgnore]
    public string CanonicalName { get; set; }

    public static string Canonical(string name) => name.Trim().ToLowerInvariant();
}
