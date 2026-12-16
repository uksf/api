using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Moq;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Services;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Signalr;

public class HubJoinAccessTests
{
    private const string ConnectionId = "connection-1";
    private const string ResourceId = "resource-1";
    private readonly Mock<HubCallerContext> _context = new();
    private readonly Mock<IGroupManager> _groups = new();

    private void Connect(Hub hub, string queryKey)
    {
        DefaultHttpContext http = new();
        http.Request.QueryString = new QueryString($"?{queryKey}={ResourceId}");
        FeatureCollection features = new();
        features.Set<IHttpContextFeature>(new HttpContextFeature { HttpContext = http });
        _context.Setup(x => x.Features).Returns(features);
        _context.Setup(x => x.ConnectionId).Returns(ConnectionId);
        hub.Context = _context.Object;
        hub.Groups = _groups.Object;
    }

    private void VerifyJoined(bool joined)
    {
        _groups.Verify(x => x.AddToGroupAsync(ConnectionId, ResourceId, It.IsAny<CancellationToken>()), joined ? Times.Once() : Times.Never());
        _context.Verify(x => x.Abort(), joined ? Times.Never() : Times.Once());
    }

    private static BoardHub Board(bool access)
    {
        Mock<IBoardService> boards = new();
        var board = new DomainBoard { Id = ResourceId };
        boards.Setup(x => x.GetBoard(ResourceId)).Returns(board);
        boards.Setup(x => x.HasAccess(board)).Returns(access);
        return new BoardHub(boards.Object);
    }

    private static CommentThreadHub Thread(bool access)
    {
        Mock<ICommentThreadAccess> threads = new();
        threads.Setup(x => x.CanRead(ResourceId)).Returns(access);
        return new CommentThreadHub(threads.Object);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_board_join_is_added_to_the_group_only_with_access(bool access)
    {
        var hub = Board(access);
        Connect(hub, "boardId");

        await hub.OnConnectedAsync();

        VerifyJoined(access);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_comment_thread_join_is_added_to_the_group_only_with_access(bool access)
    {
        var hub = Thread(access);
        Connect(hub, "threadId");

        await hub.OnConnectedAsync();

        VerifyJoined(access);
    }

    private sealed class HttpContextFeature : IHttpContextFeature
    {
        public HttpContext HttpContext { get; set; }
    }
}
