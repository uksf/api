namespace UKSF.Api.ArmaServer.Models.Persistence;

using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

public sealed class PlainObjectListBsonSerializer : SerializerBase<List<object>>
{
    public static readonly PlainObjectListBsonSerializer Instance = new();

    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, List<object> value)
    {
        PlainBsonHelper.WriteArray(context.Writer, value);
    }

    public override List<object> Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
    {
        return PlainBsonHelper.ReadArray(context.Reader);
    }
}
