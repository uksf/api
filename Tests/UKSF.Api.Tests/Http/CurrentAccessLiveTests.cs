using System;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using UKSF.Api.Signalr;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Http;

[Collection("access-fixes")]
public class CurrentAccessLiveTests
{
    private const string BoardSecret = "zx-live-board";
    private const string CommentSecret = "zx-live-comment";

    [Fact]
    public async Task A_connection_kept_after_demotion_does_not_receive_board_or_comment_payloads()
    {
        var sent = await Deliver(
            new DomainAccount
            {
                Id = "demoted",
                MembershipState = MembershipState.Member,
                Admin = false
            }
        );

        sent.Should().Be(0);
    }

    [Fact]
    public async Task A_discharged_account_that_keeps_its_admin_flag_does_not_receive_board_or_comment_payloads()
    {
        var sent = await Deliver(
            new DomainAccount
            {
                Id = "discharged",
                MembershipState = MembershipState.Discharged,
                Admin = true,
                SuperAdmin = true
            }
        );

        sent.Should().Be(0);
    }

    [Fact]
    public async Task A_current_admin_still_receives_board_and_comment_payloads()
    {
        var sent = await Deliver(
            new DomainAccount
            {
                Id = "admin",
                MembershipState = MembershipState.Member,
                Admin = true
            }
        );

        sent.Should().Be(2);
    }

    private static async Task<int> Deliver(DomainAccount account)
    {
        var accounts = new Mock<IAccountContext>();
        accounts.Setup(x => x.GetSingle(account.Id)).Returns(account);
        accounts.Setup(x => x.GetSingle(It.IsAny<System.Func<DomainAccount, bool>>()))
                .Returns(new DomainAccount { Id = "applicant", Application = new DomainApplication { ApplicationCommentThread = "thread" } });
        var threads = new Mock<ICommentThreadContext>();
        threads.Setup(x => x.GetSingle("thread")).Returns(new DomainCommentThread { Id = "thread" });
        var boards = new Mock<IBoardContext>();
        var board = new DomainBoard { Id = "board", Permissions = new BoardPermissions() };
        boards.Setup(x => x.GetSingle("board")).Returns(board);
        var permissions = Permissions();
        var access = new BoardAccess(accounts.Object, Mock.Of<IUnitsService>(), permissions);
        var comments = new CommentThreadAccess(
            threads.Object,
            boards.Object,
            Mock.Of<IBoardService>(),
            access,
            accounts.Object,
            Mock.Of<IAccountService>(),
            Mock.Of<IRanksService>(),
            Mock.Of<IRecruitmentService>(),
            Mock.Of<IHttpContextService>(),
            permissions
        );
        var connections = new LiveConnections();
        connections.Join(LiveDelivery.Board, "board-conn", account.Id, "board");
        connections.Join(LiveDelivery.Comment, "comment-conn", account.Id, "thread");
        var boardClient = new Mock<IBoardClient>();
        var commentClient = new Mock<ICommentThreadClient>();
        var boardClients = new Mock<IHubClients<IBoardClient>>();
        var commentClients = new Mock<IHubClients<ICommentThreadClient>>();
        boardClients.Setup(x => x.Client(It.IsAny<string>())).Returns(boardClient.Object);
        commentClients.Setup(x => x.Client(It.IsAny<string>())).Returns(commentClient.Object);
        var boardHub = new Mock<IHubContext<BoardHub, IBoardClient>>();
        var commentHub = new Mock<IHubContext<CommentThreadHub, ICommentThreadClient>>();
        boardHub.Setup(x => x.Clients).Returns(boardClients.Object);
        commentHub.Setup(x => x.Clients).Returns(commentClients.Object);
        var boardService = new Mock<IBoardService>();
        boardService.Setup(x => x.GetBoard("board")).Returns(board);
        var delivery = new LiveDelivery(connections, boardService.Object, access, comments, boardHub.Object, commentHub.Object);

        await delivery.SendBoard("board", client => client.ReceiveBoardUpdated(new { secret = BoardSecret }));
        await delivery.SendComment("thread", client => client.ReceiveComment(new { content = CommentSecret }));

        return boardClient.Invocations.Count + commentClient.Invocations.Count;
    }

    private static IPermissionsService Permissions()
    {
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetVariable(It.IsAny<string>())).Returns(new DomainVariableItem { Item = "" });
        var units = new Mock<IUnitsContext>();
        units.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns([]);
        return new PermissionsService(
            Mock.Of<IRanksService>(),
            units.Object,
            Mock.Of<IChainOfCommandService>(),
            Mock.Of<IRecruitmentService>(),
            variables.Object
        );
    }
}
