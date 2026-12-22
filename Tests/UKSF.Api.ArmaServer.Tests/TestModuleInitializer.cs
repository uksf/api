using System.Runtime.CompilerServices;
using MongoDB.Bson.Serialization.Conventions;
using UKSF.Api.ArmaServer.Models.Persistence;

namespace UKSF.Api.ArmaServer.Tests;

internal static class TestModuleInitializer
{
    [ModuleInitializer]
    public static void Init()
    {
        ConventionRegistry.Register(
            "ProductionConventions",
            new ConventionPack
            {
                new IgnoreExtraElementsConvention(true),
                new IgnoreIfNullConvention(true),
                new CamelCaseElementNameConvention()
            },
            _ => true
        );
        PersistenceBsonClassMaps.Register();
    }
}
