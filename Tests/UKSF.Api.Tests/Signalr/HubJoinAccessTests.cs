using System.Security.Claims;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using UKSF.Api.Signalr;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Signalr;

public class HubJoinAccessTests
{
    private const string ConnectionId = "connection-1";
    private const string ResourceId = "resource-1";
    private readonly Mock<HubCallerContext> _context = new();
    private readonly LiveConnections _connections = new();

    private void Connect(Hub hub, string queryKey)
    {
        DefaultHttpContext http = new();
        http.Request.QueryString = new QueryString($"?{queryKey}={ResourceId}");
        FeatureCollection features = new();
        features.Set<IHttpContextFeature>(new HttpContextFeature { HttpContext = http });
        _context.Setup(x => x.Features).Returns(features);
        _context.Setup(x => x.ConnectionId).Returns(ConnectionId);
        _context.Setup(x => x.User).Returns(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Sid, "user-1")])));
        hub.Context = _context.Object;
    }

    private void VerifyJoined(bool joined, string kind)
    {
        _context.Verify(x => x.Abort(), joined ? Times.Never() : Times.Once());
        _connections.For(kind, ResourceId).Should().HaveCount(joined ? 1 : 0);
    }

    private BoardHub Board(bool access)
    {
        Mock<IBoardService> boards = new();
        boards.Setup(x => x.GetBoard(ResourceId)).Returns(new DomainBoard { Id = ResourceId, Permissions = new BoardPermissions { Members = ["user-1"] } });
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("user-1")).Returns(access ? new DomainAccount { Id = "user-1", MembershipState = MembershipState.Member } : null);
        var permissions = new Mock<IPermissionsService>();
        permissions.Setup(x => x.GrantPermissions(It.IsAny<DomainAccount>())).Returns([Permissions.Member]);
        return new BoardHub(boards.Object, new BoardAccess(accounts.Object, Mock.Of<IUnitsService>(), permissions.Object), _connections);
    }

    private CommentThreadHub Thread(bool access)
    {
        Mock<ICommentThreadAccess> threads = new();
        threads.Setup(x => x.CanRead(ResourceId)).Returns(access);
        return new CommentThreadHub(threads.Object, _connections);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_board_join_is_added_to_the_group_only_with_access(bool access)
    {
        var hub = Board(access);
        Connect(hub, "boardId");

        await hub.OnConnectedAsync();

        VerifyJoined(access, LiveDelivery.Board);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_comment_thread_join_is_recorded_only_with_access(bool access)
    {
        var hub = Thread(access);
        Connect(hub, "threadId");

        await hub.OnConnectedAsync();

        VerifyJoined(access, LiveDelivery.Comment);
    }

    private sealed class HttpContextFeature : IHttpContextFeature
    {
        public HttpContext HttpContext { get; set; }
    }
}
