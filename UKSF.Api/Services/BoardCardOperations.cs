using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Services;

internal static class BoardCardOperations
{
    public static async Task<BoardCard> CreateCard(IBoardContext boardContext, string boardId, string title, string userId)
    {
        var board = boardContext.GetSingle(boardId);
        var todoColumn = board.Columns.First(c => c.Key == BoardColumnKey.Todo);

        var card = new BoardCard
        {
            Title = title,
            CreatedBy = userId,
            CreatedAt = DateTime.UtcNow,
            Order = todoColumn.Cards.Count,
            Activity =
            [
                new BoardCardActivity
                {
                    UserId = userId,
                    Timestamp = DateTime.UtcNow,
                    Description = "created this card"
                }
            ]
        };

        todoColumn.Cards.Add(card);
        await boardContext.Replace(board);
        return card;
    }

    public static async Task UpdateCard(
        IBoardContext boardContext,
        string boardId,
        string cardId,
        string title,
        string detail,
        List<string> labels,
        string assigneeId,
        string userId
    )
    {
        var board = boardContext.GetSingle(boardId);
        var (card, _) = FindCard(board, cardId);

        if (card.Title != title)
        {
            card.Activity.Add(
                new BoardCardActivity
                {
                    UserId = userId,
                    Timestamp = DateTime.UtcNow,
                    Description = $"changed title to \"{title}\""
                }
            );
        }

        if (card.AssigneeId != assigneeId)
        {
            card.Activity.Add(
                new BoardCardActivity
                {
                    UserId = userId,
                    Timestamp = DateTime.UtcNow,
                    Description = "changed assignee"
                }
            );
        }

        card.Title = title;
        card.Detail = detail;
        card.Labels = labels ?? [];
        card.AssigneeId = assigneeId;

        foreach (var label in card.Labels.Where(l => !board.Labels.Contains(l)))
        {
            board.Labels.Add(label);
        }

        await boardContext.Replace(board);
    }

    public static async Task DeleteCard(IBoardContext boardContext, string boardId, string cardId)
    {
        var board = boardContext.GetSingle(boardId);
        var (card, column) = FindCard(board, cardId);

        column.Cards.Remove(card);
        RecalculateOrder(column.Cards);

        await boardContext.Replace(board);
    }

    public static async Task<(BoardCard Card, BoardColumnKey FromColumn, List<BoardCard> TargetColumnCards)> MoveCard(
        IBoardContext boardContext,
        string boardId,
        string cardId,
        BoardColumnKey targetColumn,
        int targetIndex,
        string userId
    )
    {
        var board = boardContext.GetSingle(boardId);
        var (card, sourceColumn) = FindCard(board, cardId);
        var fromColumnKey = sourceColumn.Key;

        sourceColumn.Cards.Remove(card);
        RecalculateOrder(sourceColumn.Cards);

        var destColumn = board.Columns.First(c => c.Key == targetColumn);
        var insertIndex = Math.Clamp(targetIndex, 0, destColumn.Cards.Count);
        destColumn.Cards.Insert(insertIndex, card);
        RecalculateOrder(destColumn.Cards);

        if (targetColumn == BoardColumnKey.InProgress && fromColumnKey is BoardColumnKey.Todo or BoardColumnKey.Blocked)
        {
            card.AssigneeId ??= userId;
        }

        card.ClosedAt = targetColumn == BoardColumnKey.Done ? DateTime.UtcNow : null;

        card.Activity.Add(
            new BoardCardActivity
            {
                UserId = userId,
                Timestamp = DateTime.UtcNow,
                Description = $"moved to {targetColumn}"
            }
        );

        await boardContext.Replace(board);
        return (card, fromColumnKey, destColumn.Cards);
    }

    public static async Task<string> EnsureCommentThread(IBoardContext boardContext, ICommentThreadContext commentThreadContext, string boardId, string cardId)
    {
        var board = boardContext.GetSingle(boardId);
        var (card, _) = FindCard(board, cardId);

        if (!string.IsNullOrEmpty(card.CommentThreadId))
        {
            return card.CommentThreadId;
        }

        var thread = new DomainCommentThread
        {
            Authors = [],
            Comments = [],
            Mode = ThreadMode.All
        };

        await commentThreadContext.Add(thread);

        card.CommentThreadId = thread.Id;
        await boardContext.Replace(board);

        return thread.Id;
    }

    public static (BoardCard Card, BoardColumn Column) FindCard(DomainBoard board, string cardId)
    {
        foreach (var column in board.Columns)
        {
            var card = column.Cards.FirstOrDefault(c => c.Id == cardId);
            if (card != null)
            {
                return (card, column);
            }
        }

        throw new InvalidOperationException($"Card {cardId} not found on board {board.Id}");
    }

    private static void RecalculateOrder(List<BoardCard> cards)
    {
        for (var i = 0; i < cards.Count; i++)
        {
            cards[i].Order = i;
        }
    }
}
