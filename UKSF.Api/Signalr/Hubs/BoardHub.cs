using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using UKSF.Api.Services;
using UKSF.Api.Signalr.Clients;

namespace UKSF.Api.Signalr.Hubs;

[Authorize]
public class BoardHub(IBoardService boardService, BoardAccess boardAccess, LiveConnections connections) : Hub<IBoardClient>
{
    public const string EndPoint = "board";

    public override async Task OnConnectedAsync()
    {
        var boardId = Context.GetHttpContext()?.Request.Query["boardId"].ToString();
        var board = string.IsNullOrEmpty(boardId) ? null : boardService.GetBoard(boardId);
        var userId = Context.User?.FindFirst(ClaimTypes.Sid)?.Value;
        if (!boardAccess.CanRead(board, userId))
        {
            Context.Abort();
            return;
        }

        connections.Join(LiveDelivery.Board, Context.ConnectionId, Context.User?.FindFirst(ClaimTypes.Sid)?.Value, boardId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception exception)
    {
        connections.Leave(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }
}
