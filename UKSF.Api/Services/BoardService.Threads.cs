using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Services;

public partial class BoardService
{
    public async Task DeleteCard(string boardId, string cardId)
    {
        var board = boardContext.GetSingle(boardId);
        var (card, column) = FindCard(board, cardId);
        if (!string.IsNullOrEmpty(card.CommentThreadId))
        {
            await EnsureCommentThread(boardId, cardId);
        }

        column.Cards.Remove(card);
        RecalculateOrder(column.Cards);
        await boardContext.Replace(board);
    }

    public async Task<string> EnsureCommentThread(string boardId, string cardId)
    {
        var board = boardContext.GetSingle(boardId);
        var (card, _) = FindCard(board, cardId);
        if (!string.IsNullOrEmpty(card.CommentThreadId))
        {
            var existing = commentThreadContext.GetSingle(card.CommentThreadId);
            if (existing is not null && existing.BoardId != boardId)
            {
                await commentThreadContext.Update(existing.Id, x => x.BoardId, boardId);
            }

            return card.CommentThreadId;
        }

        var thread = new DomainCommentThread
        {
            Authors = [],
            Comments = [],
            Mode = ThreadMode.All,
            BoardId = boardId
        };
        await commentThreadContext.Add(thread);
        card.CommentThreadId = thread.Id;
        await boardContext.Replace(board);
        return thread.Id;
    }
}
