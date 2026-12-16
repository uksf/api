using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("commentthread")]
[Permissions(Permissions.Confirmed, Permissions.Member, Permissions.Discharged)]
public class CommentThreadController(
    IAccountContext accountContext,
    ICommentThreadContext commentThreadContext,
    ICommentThreadService commentThreadService,
    IDisplayNameService displayNameService,
    INotificationsService notificationsService,
    IHttpContextService httpContextService,
    ICommentThreadAccess commentThreadAccess
) : ControllerBase
{
    [HttpGet("{id}")]
    [Authorize]
    public CommentThreadsDataset Get([FromRoute] string id)
    {
        commentThreadAccess.RequireRead(id);
        var comments = commentThreadService.GetCommentThreadComments(id);
        return new CommentThreadsDataset
        {
            Comments = comments.Select(comment => new CommentThreadDataset
                {
                    Id = comment.Id.ToString(),
                    Author = comment.Author.ToString(),
                    DisplayName = displayNameService.GetDisplayName(comment.Author),
                    Content = comment.Content,
                    Timestamp = comment.Timestamp
                }
            )
        };
    }

    [HttpGet("canpost/{id}")]
    [Authorize]
    public bool GetCanPostComment([FromRoute] string id)
    {
        return commentThreadAccess.CanPost(id);
    }

    [HttpPut("{commentThreadId}")]
    [Authorize]
    public async Task AddComment([FromRoute] string commentThreadId, [FromBody] DomainComment comment)
    {
        commentThreadAccess.RequirePost(commentThreadId);
        comment.Id = ObjectId.GenerateNewId().ToString();
        comment.Timestamp = DateTime.UtcNow;
        comment.Author = httpContextService.GetUserId();
        await commentThreadService.InsertComment(commentThreadId, comment);

        var thread = commentThreadContext.GetSingle(commentThreadId);
        var participants = commentThreadService.GetCommentThreadParticipants(thread.Id);
        var applicationAccount =
            accountContext.GetSingle(x => x.Application?.ApplicationCommentThread == commentThreadId || x.Application?.RecruiterCommentThread == commentThreadId
            );

        if (applicationAccount == null)
        {
            return;
        }

        var canRead = commentThreadAccess.ReadersFor(commentThreadId);
        foreach (var participant in participants.Where(x => x != comment.Author && canRead(x)))
        {
            var link = applicationAccount.Id != participant ? $"/recruitment/{applicationAccount.Id}" : "/application";
            var actor = displayNameService.GetDisplayName(comment.Author);
            notificationsService.Add(
                new DomainNotification
                {
                    Owner = participant,
                    Icon = Icons.Comment,
                    Message = $"{actor} replied to a comment:\n\"{comment.Content}\"",
                    Link = link,
                    Kind = NotificationKind.NewReply,
                    Actor = actor,
                    Quote = comment.Content
                }
            );
        }
    }

    [HttpPost("{id}/{commentId}")]
    [Authorize]
    public async Task DeleteComment([FromRoute] string id, [FromRoute] string commentId)
    {
        commentThreadAccess.RequireDelete(id, commentId);
        var comment = commentThreadService.GetCommentThreadComments(id).FirstOrDefault(x => x.Id == commentId);
        if (comment == null)
        {
            return;
        }

        await commentThreadService.RemoveComment(id, comment);
    }
}
