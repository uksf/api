using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Models;

public class CommandMemberAccount : MongoObject
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string AttachedTroop { get; set; }

    public string Firstname { get; set; }
    public string Lastname { get; set; }
    public string Nation { get; set; }
    public List<DomainUnit> ParentUnits { get; set; }
    public Qualifications Qualifications { get; set; }
    public List<DomainTraining> Trainings { get; set; }
    public DomainRank Rank { get; set; }
    public DomainRole Role { get; set; }
    public DomainUnit Unit { get; set; }
    public List<DomainUnit> Units { get; set; }
}
