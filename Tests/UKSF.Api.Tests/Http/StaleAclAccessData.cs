using MongoDB.Bson;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Tests.Http;

public static class StaleAclAccessData
{
    public static DomainAccount Account(string id, MembershipState state) =>
        new()
        {
            Id = id,
            MembershipState = state,
            Firstname = "Pat",
            Lastname = "Member"
        };

    public static DomainBoard Board(string id, string name, BoardPermissions permissions, string threadId, string card) =>
        new()
        {
            Id = id,
            Name = name,
            Permissions = permissions,
            Columns = [new BoardColumn { Cards = [new BoardCard { Title = card, CommentThreadId = threadId }] }]
        };

    public static DomainCommentThread Thread(string id, string secret, string boardId) =>
        new()
        {
            Id = id,
            BoardId = boardId,
            Comments =
            [
                new DomainComment
                {
                    Id = ObjectId.GenerateNewId().ToString(),
                    Author = ObjectId.GenerateNewId().ToString(),
                    Content = secret
                }
            ]
        };
}
