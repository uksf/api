using System;
using System.Linq;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class TelemetryStartupOrderTests
{
    [Fact]
    public void TelemetryStartsBeforeProcessManager()
    {
        var registrations = new ServiceCollection();
        registrations.AddUksfArmaServer();
        IServiceCollection services = new ServiceCollection();
        foreach (var descriptor in registrations.Where(x => x.ServiceType == typeof(IHostedService) &&
                                                            (x.ImplementationType == typeof(TelemetryStartup) ||
                                                             x.ImplementationType == typeof(GameServerProcessManagerStartup))
                 )) services.Add(descriptor);
        services.AddSingleton(new TelemetryService(new TelemetryMemoryIndex(), new ConfigurationBuilder().Build()));
        services.AddSingleton(Mock.Of<IGameServersContext>());
        services.AddSingleton(Mock.Of<IGameServerProcessManager>());
        using var provider = services.BuildServiceProvider();

        var hosted = provider.GetServices<IHostedService>().Select(x => x.GetType()).ToArray();

        hosted.Should().Equal(typeof(TelemetryStartup), typeof(GameServerProcessManagerStartup));
    }
}
