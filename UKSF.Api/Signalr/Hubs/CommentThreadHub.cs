using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using UKSF.Api.Services;
using UKSF.Api.Signalr.Clients;

namespace UKSF.Api.Signalr.Hubs;

[Authorize]
public class CommentThreadHub(ICommentThreadAccess commentThreadAccess, LiveConnections connections) : Hub<ICommentThreadClient>
{
    public const string EndPoint = "commentThread";

    public override async Task OnConnectedAsync()
    {
        var threadId = Context.GetHttpContext()?.Request.Query["threadId"].ToString();
        if (!commentThreadAccess.CanRead(threadId))
        {
            Context.Abort();
            return;
        }

        connections.Join(LiveDelivery.Comment, Context.ConnectionId, Context.User?.FindFirst(ClaimTypes.Sid)?.Value, threadId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception exception)
    {
        connections.Leave(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }
}
