using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using FluentAssertions;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using UKSF.Api.Signalr;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class CommentThreadOwnershipTests
{
    [Fact]
    public void Former_recruiter_in_stored_authors_cannot_read_internal_thread()
    {
        var thread = new DomainCommentThread
        {
            Id = "internal",
            Mode = ThreadMode.Recruiter,
            Authors = ["former"]
        };
        var applicant = new DomainAccount { Id = "applicant", Application = new DomainApplication { RecruiterCommentThread = "internal" } };
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("former")).Returns(new DomainAccount { Id = "former" });
        accounts.Setup(x => x.GetSingle(It.IsAny<Func<DomainAccount, bool>>())).Returns(applicant);
        var threads = new Mock<ICommentThreadContext>();
        threads.Setup(x => x.GetSingle("internal")).Returns(thread);
        var access = CreateAccess(threads, accounts);

        access.CanReadFor("internal", "former").Should().BeFalse();
    }

    [Fact]
    public void Unowned_all_thread_is_not_public()
    {
        var threads = new Mock<ICommentThreadContext>();
        threads.Setup(x => x.GetSingle("orphan")).Returns(new DomainCommentThread { Id = "orphan", Mode = ThreadMode.All });
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle("member")).Returns(new DomainAccount { Id = "member" });
        var access = CreateAccess(threads, accounts);

        access.CanReadFor("orphan", "member").Should().BeFalse();
    }

    [Fact]
    public async Task Live_delivery_to_one_hundred_recipients_reads_board_once()
    {
        var boards = new Mock<IBoardContext>();
        var users = Enumerable.Range(0, 100).Select(i => $"member{i}").ToArray();
        boards.Setup(x => x.GetSingle("board")).Returns(new DomainBoard { Id = "board", Permissions = new BoardPermissions { Members = users.ToList() } });
        var threads = new Mock<ICommentThreadContext>();
        threads.Setup(x => x.GetSingle("thread")).Returns(new DomainCommentThread { Id = "thread", BoardId = "board" });
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle(It.IsAny<string>())).Returns<string>(id => new DomainAccount { Id = id, MembershipState = MembershipState.Member });
        var permissions = new Mock<IPermissionsService>();
        permissions.Setup(x => x.GrantPermissions(It.IsAny<DomainAccount>())).Returns([Permissions.Member]);
        var access = new CommentThreadAccess(
            threads.Object,
            boards.Object,
            new BoardAccess(accounts.Object, Mock.Of<IUnitsService>(), permissions.Object),
            accounts.Object,
            Mock.Of<IAccountService>(),
            Mock.Of<IRanksService>(),
            Mock.Of<IHttpContextService>(),
            permissions.Object
        );
        var connections = new LiveConnections();
        foreach (var user in users) connections.Join(LiveDelivery.Comment, user, user, "thread");
        var client = new Mock<ICommentThreadClient>();
        var clients = new Mock<IHubClients<ICommentThreadClient>>();
        clients.Setup(x => x.Client(It.IsAny<string>())).Returns(client.Object);
        var hub = new Mock<IHubContext<CommentThreadHub, ICommentThreadClient>>();
        hub.Setup(x => x.Clients).Returns(clients.Object);
        var delivery = new LiveDelivery(
            connections,
            Mock.Of<IBoardService>(),
            new BoardAccess(accounts.Object, Mock.Of<IUnitsService>(), Mock.Of<IPermissionsService>()),
            access,
            Mock.Of<IHubContext<BoardHub, IBoardClient>>(),
            hub.Object
        );

        await delivery.SendComment("thread", target => target.ReceiveComment(new { id = "c" }));

        boards.Verify(x => x.GetSingle("board"), Times.Once);
        client.Verify(x => x.ReceiveComment(It.IsAny<object>()), Times.Exactly(100));
    }

    private static CommentThreadAccess CreateAccess(Mock<ICommentThreadContext> threads, Mock<IAccountContext> accounts)
    {
        return new CommentThreadAccess(
            threads.Object,
            Mock.Of<IBoardContext>(),
            new BoardAccess(accounts.Object, Mock.Of<IUnitsService>(), Mock.Of<IPermissionsService>()),
            accounts.Object,
            Mock.Of<IAccountService>(),
            Mock.Of<IRanksService>(),
            Mock.Of<IHttpContextService>(),
            Mock.Of<IPermissionsService>()
        );
    }
}
