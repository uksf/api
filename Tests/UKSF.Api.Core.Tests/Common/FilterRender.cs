using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace UKSF.Api.Core.Tests.Common;

public static class FilterRender
{
    public static BsonValue RenderFilter<T>(this FilterDefinition<T> filterDefinition)
    {
        return filterDefinition.Render(new RenderArgs<T>(BsonSerializer.SerializerRegistry.GetSerializer<T>(), BsonSerializer.SerializerRegistry));
    }
}
