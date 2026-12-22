using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class BoardServiceMoveCardTests
{
    [Fact]
    public async Task MoveCard_clamps_negative_target_index_to_zero()
    {
        var boardId = ObjectId.GenerateNewId().ToString();
        var card = new BoardCard
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = "Card",
            Order = 0
        };
        var existing = new BoardCard
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = "Existing",
            Order = 0
        };
        var board = new DomainBoard
        {
            Id = boardId,
            Columns =
            [
                new BoardColumn { Key = BoardColumnKey.Todo, Cards = [card] },
                new BoardColumn { Key = BoardColumnKey.InProgress, Cards = [existing] }
            ]
        };

        var mockBoardContext = new Mock<IBoardContext>();
        mockBoardContext.Setup(x => x.GetSingle(boardId)).Returns(board);
        mockBoardContext.Setup(x => x.Replace(It.IsAny<DomainBoard>())).Returns(Task.CompletedTask);
        var mockHttp = new Mock<IHttpContextService>();
        mockHttp.Setup(x => x.GetUserId()).Returns("user1");

        var subject = new BoardService(
            mockBoardContext.Object,
            mockHttp.Object,
            new Mock<IUnitsService>().Object,
            new Mock<IUnitsContext>().Object,
            new Mock<IDisplayNameService>().Object,
            new Mock<ICommentThreadContext>().Object,
            new Mock<IAccountContext>().Object,
            new BoardAccess(Mock.Of<IAccountContext>(), Mock.Of<IUnitsService>(), Mock.Of<IPermissionsService>())
        );

        var (_, _, targetCards) = await subject.MoveCard(boardId, card.Id, BoardColumnKey.InProgress, -5);

        targetCards[0].Id.Should().Be(card.Id);
        targetCards[0].Order.Should().Be(0);
        targetCards[1].Id.Should().Be(existing.Id);
        targetCards[1].Order.Should().Be(1);
    }
}
