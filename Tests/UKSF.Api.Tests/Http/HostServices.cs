using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace UKSF.Api.Tests.Http;

public static class HostServices
{
    public static Mock<T> AddMock<T>(this IServiceCollection services) where T : class
    {
        Mock<T> mock = new();
        ApiHost.Replace(services, mock.Object);
        return mock;
    }
}
