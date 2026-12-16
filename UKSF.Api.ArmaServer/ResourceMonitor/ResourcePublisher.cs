using Microsoft.AspNetCore.SignalR;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.ResourceMonitor;

public class ResourcePublisher(IHubContext<ResourcesHub, IResourcesClient> hub, IResourceServerState servers, IUksfLogger logger)
{
    public async Task Publish(ResourceSample sample)
    {
        await hub.Clients.All.ReceiveResourceSample(sample);
        try
        {
            var reading = servers.Current();
            await hub.Clients.All.ReceiveRunningServers(reading.Servers, reading.Revision, sample.At);
        }
        catch (Exception exception)
        {
            logger.LogError("Resource server state failed", exception);
        }
    }
}
