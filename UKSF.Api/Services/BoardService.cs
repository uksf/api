using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Services;

public interface IBoardService
{
    IEnumerable<DomainBoard> GetAccessibleBoards();
    DomainBoard GetBoard(string boardId);
    bool HasAccess(DomainBoard board);
    List<BasicAccount> ResolveAccessMembers(BoardPermissions permissions);
    Task<DomainBoard> CreateBoard(string name, string color, BoardPermissions permissions);
    Task UpdateBoard(string boardId, string name, string color, BoardPermissions permissions, List<string> labels);
    Task SoftDeleteBoard(string boardId);
    Task<BoardCard> CreateCard(string boardId, string title);
    Task UpdateCard(string boardId, string cardId, string title, string detail, List<string> labels, string assigneeId);
    Task DeleteCard(string boardId, string cardId);

    Task<(BoardCard Card, BoardColumnKey FromColumn, List<BoardCard> TargetColumnCards)> MoveCard(
        string boardId,
        string cardId,
        BoardColumnKey targetColumn,
        int targetIndex
    );

    List<BoardCard> GetDoneCards(string boardId, int skip, int take);
    Task<string> EnsureCommentThread(string boardId, string cardId);
}

public class BoardService(
    IBoardContext boardContext,
    IHttpContextService httpContextService,
    IUnitsService unitsService,
    IUnitsContext unitsContext,
    IDisplayNameService displayNameService,
    ICommentThreadContext commentThreadContext,
    IAccountContext accountContext
) : IBoardService
{
    public IEnumerable<DomainBoard> GetAccessibleBoards()
    {
        var boards = boardContext.Get().Where(b => !b.IsDeleted);

        if (httpContextService.UserHasPermission(Permissions.Admin))
        {
            return boards;
        }

        return boards.Where(HasAccess);
    }

    public DomainBoard GetBoard(string boardId)
    {
        return boardContext.GetSingle(boardId);
    }

    public bool HasAccess(DomainBoard board)
    {
        if (httpContextService.UserHasPermission(Permissions.Admin))
        {
            return true;
        }

        var userId = httpContextService.GetUserId();

        if (board.Permissions.Members.Contains(userId))
        {
            return true;
        }

        return board.Permissions.Units.Any(unitId => board.Permissions.ExpandToSubUnits
                                               ? unitsService.AnyChildHasMember(unitId, userId)
                                               : unitsService.HasMember(unitId, userId)
        );
    }

    public List<BasicAccount> ResolveAccessMembers(BoardPermissions permissions)
    {
        HashSet<string> memberIds = [..permissions.Members];

        foreach (var unitId in permissions.Units)
        {
            var unit = unitsContext.GetSingle(unitId);
            if (unit is null)
            {
                continue;
            }

            var units = permissions.ExpandToSubUnits ? unitsService.GetAllChildren(unit, true) : [unit];
            memberIds.UnionWith(units.SelectMany(u => u.Members));
        }

        memberIds.UnionWith(accountContext.Get(a => a.Admin && a.MembershipState == MembershipState.Member).Select(a => a.Id));

        return memberIds.Select(id => new BasicAccount { Id = id, DisplayName = displayNameService.GetDisplayName(id) }).ToList();
    }

    public async Task<DomainBoard> CreateBoard(string name, string color, BoardPermissions permissions)
    {
        var board = new DomainBoard
        {
            Name = name,
            Color = color,
            CreatedBy = httpContextService.GetUserId(),
            CreatedAt = DateTime.UtcNow,
            Permissions = permissions,
            Columns =
            [
                new BoardColumn { Key = BoardColumnKey.Todo, Name = "Todo" },
                new BoardColumn { Key = BoardColumnKey.Blocked, Name = "Blocked" },
                new BoardColumn { Key = BoardColumnKey.InProgress, Name = "In Progress" },
                new BoardColumn { Key = BoardColumnKey.Review, Name = "Review" },
                new BoardColumn { Key = BoardColumnKey.Done, Name = "Done" }
            ]
        };

        await boardContext.Add(board);
        return board;
    }

    public async Task UpdateBoard(string boardId, string name, string color, BoardPermissions permissions, List<string> labels)
    {
        var board = boardContext.GetSingle(boardId);
        board.Name = name;
        board.Color = color;
        board.Permissions = permissions;
        board.Labels = labels;
        await boardContext.Replace(board);
    }

    public async Task SoftDeleteBoard(string boardId)
    {
        var board = boardContext.GetSingle(boardId);
        board.IsDeleted = true;
        await boardContext.Replace(board);
    }

    public Task<BoardCard> CreateCard(string boardId, string title)
    {
        return BoardCardOperations.CreateCard(boardContext, boardId, title, httpContextService.GetUserId());
    }

    public Task UpdateCard(string boardId, string cardId, string title, string detail, List<string> labels, string assigneeId)
    {
        return BoardCardOperations.UpdateCard(boardContext, boardId, cardId, title, detail, labels, assigneeId, httpContextService.GetUserId());
    }

    public Task DeleteCard(string boardId, string cardId)
    {
        return BoardCardOperations.DeleteCard(boardContext, boardId, cardId);
    }

    public Task<(BoardCard Card, BoardColumnKey FromColumn, List<BoardCard> TargetColumnCards)> MoveCard(
        string boardId,
        string cardId,
        BoardColumnKey targetColumn,
        int targetIndex
    )
    {
        return BoardCardOperations.MoveCard(boardContext, boardId, cardId, targetColumn, targetIndex, httpContextService.GetUserId());
    }

    public List<BoardCard> GetDoneCards(string boardId, int skip, int take)
    {
        var board = boardContext.GetSingle(boardId);
        var doneColumn = board.Columns.First(c => c.Key == BoardColumnKey.Done);

        return doneColumn.Cards.OrderByDescending(c => c.ClosedAt).Skip(skip).Take(take).ToList();
    }

    public Task<string> EnsureCommentThread(string boardId, string cardId)
    {
        return BoardCardOperations.EnsureCommentThread(boardContext, commentThreadContext, boardId, cardId);
    }
}
