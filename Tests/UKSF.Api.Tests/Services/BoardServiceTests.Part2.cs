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
    public void ResolveAccessMembers_DeduplicatesAdminWhoIsAlsoExplicitMember()
    {
        var adminId = ObjectId.GenerateNewId().ToString();
        var adminAccount = new DomainAccount
        {
            Id = adminId,
            Admin = true,
            MembershipState = MembershipState.Member
        };

        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns([adminAccount]);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(adminId)).Returns("Admin User");

        var permissions = new BoardPermissions
        {
            Units = [],
            Members = [adminId],
            ExpandToSubUnits = false
        };

        var result = _subject.ResolveAccessMembers(permissions);

        result.Should().HaveCount(1);
        result.Single().Id.Should().Be(adminId);
    }

    [Fact]
    public void ResolveAccessMembers_WithExpandToSubUnitsFalse_OnlyUsesDirectUnitMembers()
    {
        var unitId = ObjectId.GenerateNewId().ToString();
        var memberId = ObjectId.GenerateNewId().ToString();

        var unit = new DomainUnit { Id = unitId, Members = [memberId] };
        _mockUnitsContext.Setup(x => x.GetSingle(unitId)).Returns(unit);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(memberId)).Returns("Direct Member");

        var permissions = new BoardPermissions
        {
            Units = [unitId],
            Members = [],
            ExpandToSubUnits = false
        };

        var result = _subject.ResolveAccessMembers(permissions);

        result.Should().HaveCount(1);
        result.Single().Id.Should().Be(memberId);
        _mockUnitsService.Verify(x => x.GetAllChildren(It.IsAny<DomainUnit>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task CreateCard_AddsToTodoColumnWithActivity()
    {
        var boardId = ObjectId.GenerateNewId().ToString();
        var board = new DomainBoard
        {
            Id = boardId,
            Columns =
            [
                new BoardColumn { Key = BoardColumnKey.Todo, Cards = [] },
                new BoardColumn { Key = BoardColumnKey.Done, Cards = [] }
            ]
        };

        _mockBoardContext.Setup(x => x.GetSingle(boardId)).Returns(board);
        _mockBoardContext.Setup(x => x.Replace(It.IsAny<DomainBoard>())).Returns(Task.CompletedTask);

        var result = await _subject.CreateCard(boardId, "New Card");

        result.Title.Should().Be("New Card");
        result.CreatedBy.Should().Be(_userId);
        result.Activity.Should().HaveCount(1);
        result.Activity[0].Description.Should().Contain("created");
        board.Columns[0].Cards.Should().Contain(result);
    }

    [Fact]
    public async Task MoveCard_SetsAssigneeOnMoveToInProgress()
    {
        var boardId = ObjectId.GenerateNewId().ToString();
        var card = new BoardCard
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = "Card",
            Order = 0
        };
        var board = new DomainBoard
        {
            Id = boardId,
            Columns =
            [
                new BoardColumn { Key = BoardColumnKey.Todo, Cards = [card] },
                new BoardColumn { Key = BoardColumnKey.InProgress, Cards = [] },
                new BoardColumn { Key = BoardColumnKey.Done, Cards = [] }
            ]
        };

        _mockBoardContext.Setup(x => x.GetSingle(boardId)).Returns(board);
        _mockBoardContext.Setup(x => x.Replace(It.IsAny<DomainBoard>())).Returns(Task.CompletedTask);

        var (movedCard, fromColumn, _) = await _subject.MoveCard(boardId, card.Id, BoardColumnKey.InProgress, 0);

        movedCard.AssigneeId.Should().Be(_userId);
        fromColumn.Should().Be(BoardColumnKey.Todo);
    }

    [Fact]
    public async Task MoveCard_SetsClosedAtOnMoveToDone()
    {
        var boardId = ObjectId.GenerateNewId().ToString();
        var card = new BoardCard
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = "Card",
            Order = 0
        };
        var board = new DomainBoard
        {
            Id = boardId,
            Columns =
            [
                new BoardColumn { Key = BoardColumnKey.InProgress, Cards = [card] },
                new BoardColumn { Key = BoardColumnKey.Done, Cards = [] }
            ]
        };

        _mockBoardContext.Setup(x => x.GetSingle(boardId)).Returns(board);
        _mockBoardContext.Setup(x => x.Replace(It.IsAny<DomainBoard>())).Returns(Task.CompletedTask);

        var (movedCard, _, _) = await _subject.MoveCard(boardId, card.Id, BoardColumnKey.Done, 0);

        movedCard.ClosedAt.Should().NotBeNull();
        movedCard.ClosedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task DeleteCard_RemovesCardAndRecalculatesOrder()
    {
        var boardId = ObjectId.GenerateNewId().ToString();
        var card1 = new BoardCard
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = "Card 1",
            Order = 0
        };
        var card2 = new BoardCard
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = "Card 2",
            Order = 1
        };
        var card3 = new BoardCard
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = "Card 3",
            Order = 2
        };
        var board = new DomainBoard { Id = boardId, Columns = [new BoardColumn { Key = BoardColumnKey.Todo, Cards = [card1, card2, card3] }] };

        _mockBoardContext.Setup(x => x.GetSingle(boardId)).Returns(board);
        _mockBoardContext.Setup(x => x.Replace(It.IsAny<DomainBoard>())).Returns(Task.CompletedTask);

        await _subject.DeleteCard(boardId, card2.Id);

        var todoCards = board.Columns[0].Cards;
        todoCards.Should().HaveCount(2);
        todoCards[0].Order.Should().Be(0);
        todoCards[1].Order.Should().Be(1);
        todoCards.Should().NotContain(c => c.Id == card2.Id);
    }

    [Fact]
    public void GetDoneCards_ReturnsPaginatedCardsSortedByClosedAt()
    {
        var boardId = ObjectId.GenerateNewId().ToString();
        var card1 = new BoardCard
        {
            Id = "c1",
            Title = "Old",
            ClosedAt = DateTime.UtcNow.AddDays(-3)
        };
        var card2 = new BoardCard
        {
            Id = "c2",
            Title = "Recent",
            ClosedAt = DateTime.UtcNow.AddDays(-1)
        };
        var card3 = new BoardCard
        {
            Id = "c3",
            Title = "Middle",
            ClosedAt = DateTime.UtcNow.AddDays(-2)
        };
        var board = new DomainBoard { Id = boardId, Columns = [new BoardColumn { Key = BoardColumnKey.Done, Cards = [card1, card2, card3] }] };

        _mockBoardContext.Setup(x => x.GetSingle(boardId)).Returns(board);

        var result = _subject.GetDoneCards(boardId, 0, 2);

        result.Should().HaveCount(2);
        result[0].Id.Should().Be("c2");
        result[1].Id.Should().Be("c3");
    }

    [Fact]
    public async Task EnsureCommentThread_CreatesThreadIfCardHasNone()
    {
        var boardId = ObjectId.GenerateNewId().ToString();
        var card = new BoardCard
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = "Card",
            CommentThreadId = null
        };
        var board = new DomainBoard { Id = boardId, Columns = [new BoardColumn { Key = BoardColumnKey.Todo, Cards = [card] }] };

        _mockBoardContext.Setup(x => x.GetSingle(boardId)).Returns(board);
        _mockCommentThreadContext.Setup(x => x.Add(It.IsAny<DomainCommentThread>())).Returns(Task.CompletedTask);
        _mockBoardContext.Setup(x => x.Replace(It.IsAny<DomainBoard>())).Returns(Task.CompletedTask);

        var threadId = await _subject.EnsureCommentThread(boardId, card.Id);

        threadId.Should().NotBeNullOrEmpty();
        card.CommentThreadId.Should().Be(threadId);
        _mockCommentThreadContext.Verify(x => x.Add(It.IsAny<DomainCommentThread>()), Times.Once);
    }

    [Fact]
    public async Task EnsureCommentThread_ReturnsExistingThreadId()
    {
        var boardId = ObjectId.GenerateNewId().ToString();
        var existingThreadId = ObjectId.GenerateNewId().ToString();
        var card = new BoardCard
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = "Card",
            CommentThreadId = existingThreadId
        };
        var board = new DomainBoard { Id = boardId, Columns = [new BoardColumn { Key = BoardColumnKey.Todo, Cards = [card] }] };

        _mockBoardContext.Setup(x => x.GetSingle(boardId)).Returns(board);

        var threadId = await _subject.EnsureCommentThread(boardId, card.Id);

        threadId.Should().Be(existingThreadId);
        _mockCommentThreadContext.Verify(x => x.Add(It.IsAny<DomainCommentThread>()), Times.Never);
    }
}
