using Microsoft.Extensions.DependencyInjection;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

internal static class ProductionRegistration
{
    private static readonly ServiceDescriptor[] Descriptors = Capture();

    internal static void Add(IServiceCollection services)
    {
        foreach (var descriptor in Descriptors) services.Add(descriptor);
    }

    private static ServiceDescriptor[] Capture()
    {
        var services = new ServiceCollection();
        services.AddUksfArmaServer();
        return [.. services];
    }
}
