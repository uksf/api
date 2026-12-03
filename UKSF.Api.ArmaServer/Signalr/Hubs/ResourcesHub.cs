using Microsoft.AspNetCore.SignalR;
using UKSF.Api.ArmaServer.ResourceMonitor;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Signalr.Hubs;

[Permissions(Permissions.Admin)]
public class ResourcesHub(IResourceMonitor monitor) : Hub<IResourcesClient>
{
    public const string EndPoint = "resources";

    public override async Task OnConnectedAsync()
    {
        monitor.AddWatcher(Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception exception)
    {
        monitor.RemoveWatcher(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }
}
