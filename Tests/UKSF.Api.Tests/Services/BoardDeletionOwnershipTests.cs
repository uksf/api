using System;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class BoardDeletionOwnershipTests
{
    [Fact]
    public async Task Deleting_legacy_card_persists_thread_owner_before_removal()
    {
        var thread = new DomainCommentThread { Id = "thread" };
        var card = new BoardCard { Id = "card", CommentThreadId = "thread" };
        var board = new DomainBoard { Id = "board", Columns = [new BoardColumn { Cards = [card] }] };
        var boards = new Mock<IBoardContext>();
        var threads = new Mock<ICommentThreadContext>();
        boards.Setup(x => x.GetSingle("board")).Returns(board);
        threads.Setup(x => x.GetSingle("thread")).Returns(thread);
        threads.Setup(x => x.Update("thread", It.IsAny<Expression<Func<DomainCommentThread, string>>>(), "board"))
               .Callback(() => thread.BoardId = "board")
               .Returns(Task.CompletedTask);
        boards.Setup(x => x.Replace(board)).Callback(() => thread.BoardId.Should().Be("board")).Returns(Task.CompletedTask);
        var service = new BoardService(
            boards.Object,
            Mock.Of<IHttpContextService>(),
            Mock.Of<IUnitsService>(),
            Mock.Of<IUnitsContext>(),
            Mock.Of<IDisplayNameService>(),
            threads.Object,
            Mock.Of<IAccountContext>(),
            new BoardAccess(Mock.Of<IAccountContext>(), Mock.Of<IUnitsService>(), Mock.Of<IPermissionsService>())
        );

        await service.DeleteCard("board", "card");

        thread.BoardId.Should().Be("board");
        board.Columns[0].Cards.Should().BeEmpty();
    }
}
