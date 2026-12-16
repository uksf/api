using Microsoft.AspNetCore.SignalR;
using UKSF.Api.Services;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;

namespace UKSF.Api.Signalr;

public class LiveDelivery(
    LiveConnections connections,
    IBoardService boardService,
    BoardAccess boardAccess,
    ICommentThreadAccess commentThreadAccess,
    IHubContext<BoardHub, IBoardClient> boardHub,
    IHubContext<CommentThreadHub, ICommentThreadClient> commentHub
)
{
    public const string Board = "board";
    public const string Comment = "comment";

    public Task SendBoard(string boardId, Func<IBoardClient, Task> send)
    {
        var board = boardService.GetBoard(boardId);
        return Send(Board, boardId, userId => boardAccess.CanRead(board, userId), connectionId => send(boardHub.Clients.Client(connectionId)));
    }

    public Task SendComment(string threadId, Func<ICommentThreadClient, Task> send) =>
        Send(Comment, threadId, userId => commentThreadAccess.CanReadFor(threadId, userId), connectionId => send(commentHub.Clients.Client(connectionId)));

    private async Task Send(string kind, string resourceId, Func<string, bool> allowed, Func<string, Task> send)
    {
        foreach (var connection in connections.For(kind, resourceId))
        {
            if (!allowed(connection.UserId))
            {
                continue;
            }

            await send(connection.ConnectionId);
        }
    }
}
