using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using UKSF.Api.Services;
using UKSF.Api.Signalr.Clients;

namespace UKSF.Api.Signalr.Hubs;

[Authorize]
public class BoardHub(IBoardService boardService) : Hub<IBoardClient>
{
    public const string EndPoint = "board";

    public override async Task OnConnectedAsync()
    {
        var boardId = Context.GetHttpContext()?.Request.Query["boardId"].ToString();
        var board = string.IsNullOrEmpty(boardId) ? null : boardService.GetBoard(boardId);
        if (board is null || board.IsDeleted || !boardService.HasAccess(board))
        {
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, boardId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception exception)
    {
        var boardId = Context.GetHttpContext().Request.Query["boardId"];
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, boardId);
        await base.OnDisconnectedAsync(exception);
    }
}
