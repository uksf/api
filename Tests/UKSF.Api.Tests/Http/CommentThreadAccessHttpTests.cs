using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class CommentThreadAccessHttpTests : IAsyncLifetime
{
    private const string HiddenContent = "zx-hidden-board-comment";
    private readonly string _callerId = ObjectId.GenerateNewId().ToString();
    private readonly string _otherId = ObjectId.GenerateNewId().ToString();
    private readonly string _hiddenBoardId = ObjectId.GenerateNewId().ToString();
    private readonly string _hiddenThreadId = ObjectId.GenerateNewId().ToString();
    private readonly string _visibleThreadId = ObjectId.GenerateNewId().ToString();
    private readonly string _hiddenOwnCommentId = ObjectId.GenerateNewId().ToString();
    private readonly string _visibleOwnCommentId = ObjectId.GenerateNewId().ToString();
    private readonly string _visibleOtherCommentId = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                services.AddMock<IPermissionsService>()
                        .Setup(x => x.GrantPermissions(It.Is<DomainAccount>(account => account.Id == _callerId)))
                        .Returns([Permissions.Member]);
                services.AddMock<IRanksService>();
                services.AddMock<IRecruitmentService>();
                services.AddMock<INotificationsService>();
                services.AddMock<IUnitsService>();
                services.AddTransient<BoardAccess>();
                services.AddSingleton<ICommentThreadContext, CommentThreadContext>();
                services.AddSingleton<IBoardContext, BoardContext>();
                services.AddSingleton<ICommentThreadService, CommentThreadService>();
                services.AddScoped<IAccountService, AccountService>();
                services.AddScoped<ICommentThreadAccess, CommentThreadAccess>();
            }
        );
        await _host.Database.GetCollection<DomainAccount>("accounts")
                   .InsertManyAsync([new DomainAccount { Id = _callerId }, new DomainAccount { Id = _otherId }]);
        await _host.Database.GetCollection<DomainBoard>("boards")
                   .InsertManyAsync([Board(_hiddenBoardId, _hiddenThreadId), Board(ObjectId.GenerateNewId().ToString(), _visibleThreadId)]);
        await Threads()
            .InsertManyAsync(
                [
                    Thread(_hiddenThreadId, Comment(_hiddenOwnCommentId, _callerId, HiddenContent)),
                    Thread(_visibleThreadId, Comment(_visibleOwnCommentId, _callerId, "mine"), Comment(_visibleOtherCommentId, _otherId, "theirs"))
                ]
            );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private DomainBoard Board(string id, string threadId)
    {
        return new DomainBoard
        {
            Id = id,
            Permissions = new BoardPermissions { Members = id == _hiddenBoardId ? [] : [_callerId] },
            Columns = [new BoardColumn { Cards = [new BoardCard { Id = ObjectId.GenerateNewId().ToString(), CommentThreadId = threadId }] }]
        };
    }

    private static DomainComment Comment(string id, string author, string content) =>
        new()
        {
            Id = id,
            Author = author,
            Content = content
        };

    private static DomainCommentThread Thread(string id, params DomainComment[] comments) =>
        new()
        {
            Id = id,
            Authors = [],
            Comments = comments
        };

    private IMongoCollection<DomainCommentThread> Threads() => _host.Database.GetCollection<DomainCommentThread>("commentThreads");

    private async Task<string[]> StoredCommentIds(string threadId) =>
        (await Threads().Find(x => x.Id == threadId).SingleAsync()).Comments.Select(x => x.Id).ToArray();

    private HttpClient Caller() => _host.As(_callerId, Permissions.Member);

    [Fact]
    public async Task Reading_a_thread_on_a_board_the_caller_cannot_see_is_denied()
    {
        var response = await Caller().GetAsync($"/commentthread/{_hiddenThreadId}");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().NotContain(HiddenContent);
    }

    [Fact]
    public async Task Posting_to_a_thread_the_caller_cannot_see_is_denied_and_adds_nothing()
    {
        var response = await Caller().PutAsJsonAsync($"/commentthread/{_hiddenThreadId}", new { content = "zx-new" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await StoredCommentIds(_hiddenThreadId)).Should().Equal(_hiddenOwnCommentId);
    }

    [Fact]
    public async Task Deleting_even_an_own_comment_on_a_thread_the_caller_cannot_see_is_denied()
    {
        var response = await Caller().PostAsync($"/commentthread/{_hiddenThreadId}/{_hiddenOwnCommentId}", null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await StoredCommentIds(_hiddenThreadId)).Should().Equal(_hiddenOwnCommentId);
    }

    [Fact]
    public async Task Deleting_another_authors_comment_on_a_visible_thread_is_denied()
    {
        var response = await Caller().PostAsync($"/commentthread/{_visibleThreadId}/{_visibleOtherCommentId}", null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await StoredCommentIds(_visibleThreadId)).Should().Equal(_visibleOwnCommentId, _visibleOtherCommentId);
    }

    [Fact]
    public async Task The_author_reads_and_deletes_their_own_comment_on_a_visible_thread()
    {
        var read = await Caller().GetAsync($"/commentthread/{_visibleThreadId}");
        var delete = await Caller().PostAsync($"/commentthread/{_visibleThreadId}/{_visibleOwnCommentId}", null);

        read.StatusCode.Should().Be(HttpStatusCode.OK);
        (await read.Content.ReadAsStringAsync()).Should().Contain("theirs");
        delete.StatusCode.Should().Be(HttpStatusCode.OK);
        (await StoredCommentIds(_visibleThreadId)).Should().Equal(_visibleOtherCommentId);
    }
}
