using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using UKSF.Api.Signalr;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class CommentThreadBoardAccessTests
{
    [Fact]
    public void A_deleted_card_does_not_make_its_thread_public()
    {
        var board = new DomainBoard
        {
            Id = "board",
            IsDeleted = false,
            Permissions = new BoardPermissions { Members = ["member"] }
        };
        var boards = new Mock<IBoardContext>();
        boards.Setup(x => x.GetSingle("board")).Returns(board);
        boards.Setup(x => x.Get()).Returns([]);
        var threads = new Mock<ICommentThreadContext>();
        threads.Setup(x => x.GetSingle("thread"))
        .Returns(
            new DomainCommentThread
            {
                Id = "thread",
                BoardId = "board",
                Mode = ThreadMode.All
            }
        );
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("member")).Returns(new DomainAccount { Id = "member" });
        accounts.Setup(x => x.GetSingle("outsider")).Returns(new DomainAccount { Id = "outsider" });
        var access = new CommentThreadAccess(
            threads.Object,
            boards.Object,
            new Mock<IBoardService>().Object,
            new BoardAccess(accounts.Object, new Mock<IUnitsService>().Object, Mock.Of<IPermissionsService>()),
            accounts.Object,
            new Mock<IAccountService>().Object,
            new Mock<IRanksService>().Object,
            new Mock<IRecruitmentService>().Object,
            new Mock<IHttpContextService>().Object,
            Mock.Of<IPermissionsService>()
        );

        access.CanReadFor("thread", "member").Should().BeTrue();
        access.CanReadFor("thread", "outsider").Should().BeFalse();
    }

    [Fact]
    public void A_former_recruiter_cannot_read_an_application_thread()
    {
        var threads = new Mock<ICommentThreadContext>();
        threads.Setup(x => x.GetSingle("thread"))
        .Returns(
            new DomainCommentThread
            {
                Id = "thread",
                Mode = ThreadMode.Recruiter,
                Authors = ["applicant"]
            }
        );
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("former")).Returns(new DomainAccount { Id = "former" });
        var recruitment = new Mock<IRecruitmentService>();
        recruitment.Setup(x => x.IsRecruiter(It.IsAny<DomainAccount>())).Returns(false);
        var access = new CommentThreadAccess(
            threads.Object,
            new Mock<IBoardContext>().Object,
            new Mock<IBoardService>().Object,
            new BoardAccess(accounts.Object, new Mock<IUnitsService>().Object, Mock.Of<IPermissionsService>()),
            accounts.Object,
            new Mock<IAccountService>().Object,
            new Mock<IRanksService>().Object,
            recruitment.Object,
            new Mock<IHttpContextService>().Object,
            Mock.Of<IPermissionsService>()
        );

        access.CanReadFor("thread", "former").Should().BeFalse();
    }

    [Fact]
    public async Task A_revoked_connection_does_not_receive_the_comment()
    {
        var connections = new LiveConnections();
        connections.Join(LiveDelivery.Comment, "kept", "member", "thread");
        connections.Join(LiveDelivery.Comment, "dropped", "outsider", "thread");
        var client = new Mock<ICommentThreadClient>();
        var clients = new Mock<IHubClients<ICommentThreadClient>>();
        clients.Setup(x => x.Client(It.IsAny<string>())).Returns(client.Object);
        var hub = new Mock<IHubContext<CommentThreadHub, ICommentThreadClient>>();
        hub.Setup(x => x.Clients).Returns(clients.Object);
        var access = new Mock<ICommentThreadAccess>();
        access.Setup(x => x.ReadersFor("thread")).Returns((string userId) => userId == "member");
        var delivery = new LiveDelivery(
            connections,
            new Mock<IBoardService>().Object,
            new BoardAccess(new Mock<IAccountContext>().Object, new Mock<IUnitsService>().Object, Mock.Of<IPermissionsService>()),
            access.Object,
            new Mock<IHubContext<BoardHub, IBoardClient>>().Object,
            hub.Object
        );

        await delivery.SendComment("thread", target => target.ReceiveComment(new { id = "c1" }));

        clients.Verify(x => x.Client("kept"), Times.Once);
        clients.Verify(x => x.Client("dropped"), Times.Never);
    }
}
