using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public partial class BoardServiceTests
{
    [Fact]
    public async Task UpdateCard_AddsNewLabelsToBoardPool()
    {
        var boardId = ObjectId.GenerateNewId().ToString();
        var card = new BoardCard
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = "Card",
            Labels = []
        };
        var board = new DomainBoard
        {
            Id = boardId,
            Labels = ["existing-label"],
            Columns = [new BoardColumn { Key = BoardColumnKey.Todo, Cards = [card] }]
        };

        _mockBoardContext.Setup(x => x.GetSingle(boardId)).Returns(board);
        _mockBoardContext.Setup(x => x.Replace(It.IsAny<DomainBoard>())).Returns(Task.CompletedTask);

        await _subject.UpdateCard(boardId, card.Id, "Updated", "Detail", ["existing-label", "new-label"], null);

        board.Labels.Should().Contain("new-label");
        board.Labels.Should().Contain("existing-label");
        card.Title.Should().Be("Updated");
        card.Detail.Should().Be("Detail");
    }

    [Fact]
    public async Task SoftDeleteBoard_SetsIsDeletedTrue()
    {
        var boardId = ObjectId.GenerateNewId().ToString();
        var board = new DomainBoard { Id = boardId, IsDeleted = false };

        _mockBoardContext.Setup(x => x.GetSingle(boardId)).Returns(board);
        _mockBoardContext.Setup(x => x.Replace(It.IsAny<DomainBoard>())).Returns(Task.CompletedTask);

        await _subject.SoftDeleteBoard(boardId);

        board.IsDeleted.Should().BeTrue();
        _mockBoardContext.Verify(x => x.Replace(board), Times.Once);
    }

    [Fact]
    public void GetAccessibleBoards_NonAdminOnlySeesAccessibleBoards()
    {
        var unitId = ObjectId.GenerateNewId().ToString();
        var accessibleBoard = new DomainBoard
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Accessible",
            Permissions = new BoardPermissions { Members = [_userId] }
        };
        var inaccessibleBoard = new DomainBoard
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Inaccessible",
            Permissions = new BoardPermissions { Members = [ObjectId.GenerateNewId().ToString()] }
        };

        _mockBoardContext.Setup(x => x.Get()).Returns([accessibleBoard, inaccessibleBoard]);
        _mockHttpContextService.Setup(x => x.UserHasPermission(Permissions.Admin)).Returns(false);

        var result = _subject.GetAccessibleBoards().ToList();

        result.Should().HaveCount(1);
        result.Single().Name.Should().Be("Accessible");
    }
}
