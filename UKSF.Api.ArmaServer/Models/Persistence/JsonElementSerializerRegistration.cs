using MongoDB.Bson;
using MongoDB.Bson.Serialization;

namespace UKSF.Api.ArmaServer.Models.Persistence;

internal static class JsonElementSerializerRegistration
{
    public static void Register(Func<JsonElementBsonSerializer, bool> register)
    {
        try
        {
            register(new JsonElementBsonSerializer());
        }
        catch (BsonSerializationException exception)
        {
            throw new BsonSerializationException(
                $"JsonElement serializer conflict: a different serializer is already registered ({exception.Message})",
                exception
            );
        }
    }
}
