using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Services;

public interface ICommentThreadAccess
{
    bool CanRead(string threadId);
    bool CanReadFor(string threadId, string userId);
    Func<string, bool> ReadersFor(string threadId);
    bool CanPost(string threadId);
    void RequireRead(string threadId);
    void RequirePost(string threadId);
    void RequireDelete(string threadId, string commentId);
}

public class CommentThreadAccess(
    ICommentThreadContext commentThreadContext,
    IBoardContext boardContext,
    IBoardService boardService,
    BoardAccess boardAccess,
    IAccountContext accountContext,
    IAccountService accountService,
    IRanksService ranksService,
    IRecruitmentService recruitmentService,
    IHttpContextService httpContextService,
    IPermissionsService permissionsService
) : ICommentThreadAccess
{
    private sealed record Owner(DomainCommentThread Thread, DomainBoard Board, bool BoardThread, string ApplicantId, bool Internal);

    private Owner Resolve(string threadId)
    {
        if (string.IsNullOrEmpty(threadId)) return null;
        var thread = commentThreadContext.GetSingle(threadId);
        if (thread is null) return null;
        var board = !string.IsNullOrEmpty(thread.BoardId)
            ? boardContext.GetSingle(thread.BoardId)
            : boardContext.Get().FirstOrDefault(x => x.Columns?.Any(column => column.Cards?.Any(card => card.CommentThreadId == thread.Id) == true) == true);
        if (board is not null || !string.IsNullOrEmpty(thread.BoardId))
        {
            return new Owner(thread, board, true, null, false);
        }

        var account = accountContext.GetSingle(x => x.Application != null &&
                                                    (x.Application.ApplicationCommentThread == threadId || x.Application.RecruiterCommentThread == threadId)
        );
        return new Owner(
            thread,
            null,
            false,
            account?.Application?.ApplicationCommentThread == threadId ? account.Id : null,
            account?.Application?.RecruiterCommentThread == threadId
        );
    }

    public bool CanRead(string threadId)
    {
        var owner = Resolve(threadId);
        if (owner is null) return false;
        if (owner.BoardThread) return owner.Board is not null && !owner.Board.IsDeleted && boardService.HasAccess(owner.Board);
        var admin = httpContextService.UserHasPermission(Permissions.Admin);
        if (admin) return true;
        if (owner.ApplicantId is null && !owner.Internal) return false;
        return owner.ApplicantId == httpContextService.GetUserId() || recruitmentService.IsRecruiter(accountService.GetUserAccount());
    }

    public bool CanReadFor(string threadId, string userId) => ReadersFor(threadId)(userId);

    public Func<string, bool> ReadersFor(string threadId)
    {
        var owner = Resolve(threadId);
        return userId => CanReadFor(owner, userId);
    }

    private bool CanReadFor(Owner owner, string userId)
    {
        if (owner is null || string.IsNullOrEmpty(userId)) return false;
        if (owner.BoardThread) return boardAccess.CanRead(owner.Board, userId);
        var account = accountContext.GetSingle(userId);
        if (account is not null && permissionsService.GrantPermissions(account)?.Contains(Permissions.Admin) == true) return true;
        if (owner.ApplicantId is null && !owner.Internal) return false;
        return owner.ApplicantId == userId || account is not null && recruitmentService.IsRecruiter(account);
    }

    public bool CanPost(string threadId)
    {
        var thread = commentThreadContext.GetSingle(threadId);
        if (thread is null || !CanRead(threadId)) return false;
        var admin = httpContextService.UserHasPermission(Permissions.Admin);
        var account = accountService.GetUserAccount();
        return thread.Mode switch
        {
            ThreadMode.Ranksuperior        => RankMatch(thread, account, admin, ranksService.IsSuperior),
            ThreadMode.Rankequal           => RankMatch(thread, account, admin, ranksService.IsEqual),
            ThreadMode.Ranksuperiororequal => RankMatch(thread, account, admin, ranksService.IsSuperiorOrEqual),
            _                              => true
        };
    }

    private bool RankMatch(DomainCommentThread thread, DomainAccount account, bool admin, Func<string, string, bool> match)
    {
        if (admin) return true;
        return account is not null &&
               thread.Authors?.Any(id =>
                   {
                       var author = accountContext.GetSingle(id);
                       return author is not null && match(account.Rank, author.Rank);
                   }
               ) ==
               true;
    }

    public void RequireRead(string threadId)
    {
        if (!CanRead(threadId)) throw new AccessDeniedException("You do not have access to this thread");
    }

    public void RequirePost(string threadId)
    {
        if (!CanPost(threadId)) throw new AccessDeniedException("You cannot post to this thread");
    }

    public void RequireDelete(string threadId, string commentId)
    {
        RequireRead(threadId);
        var comment = commentThreadContext.GetSingle(threadId)?.Comments.FirstOrDefault(x => x.Id == commentId);
        if (comment is null || comment.Author != httpContextService.GetUserId())
        {
            throw new AccessDeniedException("You can only delete your own comment");
        }
    }
}
