using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Services;

public interface ICommentThreadAccess
{
    bool CanRead(string threadId);
    bool CanPost(string threadId);
    void RequireRead(string threadId);
    void RequirePost(string threadId);
    void RequireDelete(string threadId, string commentId);
}

public class CommentThreadAccess(
    ICommentThreadContext commentThreadContext,
    IBoardContext boardContext,
    IBoardService boardService,
    IAccountContext accountContext,
    IAccountService accountService,
    IRanksService ranksService,
    IRecruitmentService recruitmentService,
    IHttpContextService httpContextService
) : ICommentThreadAccess
{
    public bool CanRead(string threadId)
    {
        if (string.IsNullOrEmpty(threadId))
        {
            return false;
        }

        var thread = commentThreadContext.GetSingle(threadId);
        if (thread is null)
        {
            return false;
        }

        var board = BoardFor(threadId);
        if (board is not null)
        {
            return !board.IsDeleted && boardService.HasAccess(board);
        }

        return thread.Mode switch
        {
            ThreadMode.Recruiter                                                              => IsRecruiterParticipant(thread),
            ThreadMode.Ranksuperior or ThreadMode.Rankequal or ThreadMode.Ranksuperiororequal => CanPost(thread),
            _                                                                                 => true
        };
    }

    public bool CanPost(string threadId)
    {
        var thread = commentThreadContext.GetSingle(threadId);
        return thread is not null && CanRead(threadId) && CanPost(thread);
    }

    public void RequireRead(string threadId)
    {
        if (!CanRead(threadId))
        {
            throw new AccessDeniedException("You do not have access to this thread");
        }
    }

    public void RequirePost(string threadId)
    {
        var thread = commentThreadContext.GetSingle(threadId);
        if (thread is null || !CanRead(threadId) || !CanPost(thread))
        {
            throw new AccessDeniedException("You cannot post to this thread");
        }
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

    private bool CanPost(DomainCommentThread thread)
    {
        var admin = httpContextService.UserHasPermission(Permissions.Admin);
        return thread.Mode switch
        {
            ThreadMode.Recruiter           => IsRecruiterParticipant(thread),
            ThreadMode.Ranksuperior        => RankMatch(thread, admin, ranksService.IsSuperior),
            ThreadMode.Rankequal           => RankMatch(thread, admin, ranksService.IsEqual),
            ThreadMode.Ranksuperiororequal => RankMatch(thread, admin, ranksService.IsSuperiorOrEqual),
            _                              => true
        };
    }

    private bool IsRecruiterParticipant(DomainCommentThread thread)
    {
        var userId = httpContextService.GetUserId();
        return thread.Authors?.Any(x => x == userId) == true ||
               httpContextService.UserHasPermission(Permissions.Admin) ||
               recruitmentService.IsRecruiter(accountService.GetUserAccount());
    }

    private bool RankMatch(DomainCommentThread thread, bool admin, Func<string, string, bool> match)
    {
        var account = accountService.GetUserAccount();
        if (account is null)
        {
            return admin;
        }

        return thread.Authors?.Any(authorId =>
                   {
                       var author = accountContext.GetSingle(authorId);
                       return admin || author is not null && match(account.Rank, author.Rank);
                   }
               ) ==
               true;
    }

    private DomainBoard BoardFor(string threadId)
    {
        return boardContext.Get()
                           .FirstOrDefault(board => board.Columns?.Any(column => column.Cards?.Any(card => card.CommentThreadId == threadId) == true) == true);
    }
}
