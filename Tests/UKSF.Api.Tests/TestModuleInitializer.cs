using System.Runtime.CompilerServices;
using MongoDB.Bson.Serialization.Conventions;

namespace UKSF.Api.Tests;

internal static class TestModuleInitializer
{
    [ModuleInitializer]
    public static void Init()
    {
        ConventionRegistry.Register("TestCamelCase", new ConventionPack { new CamelCaseElementNameConvention() }, _ => true);
    }
}
