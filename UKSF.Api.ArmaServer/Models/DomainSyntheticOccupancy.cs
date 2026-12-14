using UKSF.Api.Core.Models;

namespace UKSF.Api.ArmaServer.Models;

public class DomainSyntheticOccupancy : MongoObject
{
    public string RunId { get; set; }
    public string Marker { get; set; }
    public List<TrackedProcess> Processes { get; set; } = [];
    public List<string> Units { get; set; } = [];
}
