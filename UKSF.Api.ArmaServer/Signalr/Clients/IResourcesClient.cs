using UKSF.Api.ArmaServer.ResourceMonitor;

namespace UKSF.Api.ArmaServer.Signalr.Clients;

public interface IResourcesClient
{
    Task ReceiveResourceSample(ResourceSample sample);
    Task ReceiveRunningServers(IReadOnlyList<RunningServer> servers, long revision, DateTime? sampleAt = null);
}
