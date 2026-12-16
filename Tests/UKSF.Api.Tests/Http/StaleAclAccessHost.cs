using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Mappers;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using UKSF.Api.Signalr;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;

namespace UKSF.Api.Tests.Http;

public sealed class StaleAclAccessHost : IAsyncDisposable
{
    public const string ExplicitCard = "zx-explicit-card";
    public const string UnitCard = "zx-unit-card";
    public const string BoardThreadSecret = "zx-board-thread";
    public const string UnitThreadSecret = "zx-unit-thread";
    public const string PublicSecret = "zx-public-thread";
    public const string InternalSecret = "zx-internal-thread";
    public const string ApplicantName = "zx-applicant-name";

    public readonly string DischargedExplicitId = ObjectId.GenerateNewId().ToString();
    public readonly string DischargedUnitId = ObjectId.GenerateNewId().ToString();
    public readonly string DeletedId = ObjectId.GenerateNewId().ToString();
    public readonly string CurrentMemberId = ObjectId.GenerateNewId().ToString();
    public readonly string DischargedRecruiterId = ObjectId.GenerateNewId().ToString();
    public readonly string CurrentRecruiterId = ObjectId.GenerateNewId().ToString();
    public readonly string ApplicantId = ObjectId.GenerateNewId().ToString();
    public readonly string ExplicitBoardId = ObjectId.GenerateNewId().ToString();
    public readonly string UnitBoardId = ObjectId.GenerateNewId().ToString();
    public readonly string BoardThreadId = ObjectId.GenerateNewId().ToString();
    public readonly string UnitThreadId = ObjectId.GenerateNewId().ToString();
    public readonly string PublicThreadId = ObjectId.GenerateNewId().ToString();
    public readonly string InternalThreadId = ObjectId.GenerateNewId().ToString();
    public readonly Mock<IHubClients<IBoardClient>> BoardClients = new();
    public readonly Mock<IHubClients<ICommentThreadClient>> CommentClients = new();
    public readonly Mock<IUnitsService> Units = new();
    private readonly string _aclUnitId = ObjectId.GenerateNewId().ToString();
    private readonly string _recruitmentUnitId = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public LiveConnections Connections => _host.Services.GetRequiredService<LiveConnections>();

    public async Task Start()
    {
        var variables = Variables();
        _host = await ApiHost.Start(services =>
            {
                ApiHost.Replace(services, variables.Object);
                services.AddSingleton<IUnitsContext, UnitsContext>();
                services.AddSingleton<IBoardContext, BoardContext>();
                services.AddSingleton<ICommentThreadContext, CommentThreadContext>();
                services.AddMock<IChainOfCommandService>();
                services.AddMock<IRanksService>();
                services.AddMock<IAccountMapper>();
                services.AddSingleton(Units.Object);
                services.AddTransient<IRecruitmentService, RecruitmentService>();
                services.AddTransient<IPermissionsService, PermissionsService>();
                services.AddTransient<BoardAccess>();
                services.AddTransient<IBoardService, BoardService>();
                services.AddScoped<IAccountService, AccountService>();
                services.AddScoped<ICommentThreadAccess, CommentThreadAccess>();
                services.AddSingleton<ICommentThreadService, CommentThreadService>();
                services.AddSingleton(new LiveConnections());
                services.AddSingleton(BoardHub());
                services.AddSingleton(CommentHub());
                services.AddTransient<LiveDelivery>();
                services.AddMock<INotificationsService>();
            }
        );
        Units.Setup(x => x.HasMember(It.IsAny<string>(), It.IsAny<string>()))
             .Returns<string, string>((unitId, memberId) => UnitMembers(unitId).Contains(memberId));
        Units.Setup(x => x.AnyChildHasMember(It.IsAny<string>(), It.IsAny<string>()))
             .Returns<string, string>((unitId, memberId) => UnitMembers(unitId).Contains(memberId));
        await Seed();
    }

    public HttpClient Client(string accountId) => _host.As(accountId, CurrentAccessHost.StaleRoles);

    public Task<bool> AdmitBoard(string boardId, string userId, params string[] roles) => Admit(boardId, userId, roles, true);

    public Task<bool> AdmitThread(string threadId, string userId, params string[] roles) => Admit(threadId, userId, roles, false);

    public async Task<List<string>> DispatchBoard(string boardId) => await Dispatch(boardId, true);

    public async Task<List<string>> DispatchThread(string threadId) => await Dispatch(threadId, false);

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private async Task<bool> Admit(string resourceId, string userId, string[] roles, bool board)
    {
        var connectionId = $"{resourceId}-{userId}-{Guid.NewGuid():N}";
        using var scope = _host.Services.CreateScope();
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(Claims(userId, roles), "Bearer")),
            Request = { QueryString = new QueryString($"?boardId={resourceId}&threadId={resourceId}") }
        };
        _host.Services.GetRequiredService<IHttpContextAccessor>().HttpContext = http;
        var context = new Mock<HubCallerContext>();
        var features = new FeatureCollection();
        features.Set<IHttpContextFeature>(new HttpContextFeature { HttpContext = http });
        context.Setup(x => x.Features).Returns(features);
        context.Setup(x => x.ConnectionId).Returns(connectionId);
        context.Setup(x => x.User).Returns(http.User);
        Hub hub = board
            ? ActivatorUtilities.CreateInstance<BoardHub>(scope.ServiceProvider)
            : ActivatorUtilities.CreateInstance<CommentThreadHub>(scope.ServiceProvider);
        hub.Context = context.Object;
        await hub.OnConnectedAsync();
        return Connections.For(LiveDelivery.Board, resourceId).Any(x => x.ConnectionId == connectionId) ||
               Connections.For(LiveDelivery.Comment, resourceId).Any(x => x.ConnectionId == connectionId);
    }

    private async Task<List<string>> Dispatch(string resourceId, bool board)
    {
        List<string> sent = [];
        if (board)
        {
            BoardClients.Setup(x => x.Client(It.IsAny<string>())).Callback<string>(sent.Add).Returns(Mock.Of<IBoardClient>());
        }
        else
        {
            CommentClients.Setup(x => x.Client(It.IsAny<string>())).Callback<string>(sent.Add).Returns(Mock.Of<ICommentThreadClient>());
        }

        using var scope = _host.Services.CreateScope();
        var delivery = scope.ServiceProvider.GetRequiredService<LiveDelivery>();
        if (board)
        {
            await delivery.SendBoard(resourceId, client => client.ReceiveBoardUpdated(new { }));
        }
        else
        {
            await delivery.SendComment(resourceId, client => client.ReceiveComment(new { }));
        }

        return sent;
    }

    private IHubContext<BoardHub, IBoardClient> BoardHub()
    {
        var hub = new Mock<IHubContext<BoardHub, IBoardClient>>();
        hub.Setup(x => x.Clients).Returns(BoardClients.Object);
        return hub.Object;
    }

    private IHubContext<CommentThreadHub, ICommentThreadClient> CommentHub()
    {
        var hub = new Mock<IHubContext<CommentThreadHub, ICommentThreadClient>>();
        hub.Setup(x => x.Clients).Returns(CommentClients.Object);
        return hub.Object;
    }

    private List<string> UnitMembers(string unitId)
    {
        var unit = _host.Database.GetCollection<DomainUnit>("units").Find(x => x.Id == unitId).FirstOrDefault();
        return unit?.Members ?? [];
    }

    private Mock<IVariablesService> Variables()
    {
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState(It.IsAny<string>())).Returns(false);
        variables.Setup(x => x.GetVariable(It.IsAny<string>())).Returns(new DomainVariableItem { Item = ObjectId.GenerateNewId().ToString() });
        variables.Setup(x => x.GetVariable("UNIT_ID_RECRUITMENT")).Returns(new DomainVariableItem { Item = _recruitmentUnitId });
        variables.Setup(x => x.GetVariable("TESTER_ACCOUNT_IDS")).Returns(new DomainVariableItem { Item = "" });
        return variables;
    }

    private static IEnumerable<Claim> Claims(string userId, string[] roles)
    {
        yield return new Claim(ClaimTypes.Sid, userId);
        foreach (var role in roles)
        {
            yield return new Claim(ClaimTypes.Role, role);
        }
    }

    private async Task Seed()
    {
        await _host.Database.GetCollection<DomainAccount>("accounts")
                   .InsertManyAsync(
                       [
                           Account(DischargedExplicitId, MembershipState.Discharged),
                           Account(DischargedUnitId, MembershipState.Discharged),
                           Account(CurrentMemberId, MembershipState.Member),
                           Account(DischargedRecruiterId, MembershipState.Discharged),
                           Account(CurrentRecruiterId, MembershipState.Member),
                           new DomainAccount
                           {
                               Id = ApplicantId,
                               MembershipState = MembershipState.Confirmed,
                               Firstname = ApplicantName,
                               Lastname = "Hidden",
                               Application = new DomainApplication
                               {
                                   State = ApplicationState.Waiting,
                                   Recruiter = CurrentRecruiterId,
                                   ApplicationCommentThread = PublicThreadId,
                                   RecruiterCommentThread = InternalThreadId
                               }
                           }
                       ]
                   );
        await _host.Database.GetCollection<DomainUnit>("units")
                   .InsertManyAsync(
                       [
                           new DomainUnit
                           {
                               Id = _aclUnitId,
                               Members = [DischargedUnitId, CurrentMemberId],
                               Name = "Acl"
                           },
                           new DomainUnit
                           {
                               Id = _recruitmentUnitId,
                               Members = [DischargedRecruiterId, CurrentRecruiterId],
                               Name = "Recruitment"
                           }
                       ]
                   );
        await _host.Database.GetCollection<DomainBoard>("boards")
                   .InsertManyAsync(
                       [
                           Board(
                               ExplicitBoardId,
                               "zx-explicit-board",
                               new BoardPermissions { Members = [DischargedExplicitId, CurrentMemberId, DeletedId] },
                               BoardThreadId,
                               ExplicitCard
                           ),
                           Board(UnitBoardId, "zx-unit-board", new BoardPermissions { Units = [_aclUnitId], ExpandToSubUnits = false }, UnitThreadId, UnitCard)
                       ]
                   );
        await _host.Database.GetCollection<DomainCommentThread>("commentThreads")
                   .InsertManyAsync(
                       [
                           Thread(BoardThreadId, BoardThreadSecret, ExplicitBoardId),
                           Thread(UnitThreadId, UnitThreadSecret, UnitBoardId),
                           Thread(PublicThreadId, PublicSecret, null),
                           Thread(InternalThreadId, InternalSecret, null)
                       ]
                   );
    }

    private static DomainAccount Account(string id, MembershipState state) =>
        new()
        {
            Id = id,
            MembershipState = state,
            Firstname = "Pat",
            Lastname = "Member"
        };

    private static DomainBoard Board(string id, string name, BoardPermissions permissions, string threadId, string card) =>
        new()
        {
            Id = id,
            Name = name,
            Permissions = permissions,
            Columns = [new BoardColumn { Cards = [new BoardCard { Title = card, CommentThreadId = threadId }] }]
        };

    private static DomainCommentThread Thread(string id, string secret, string boardId) =>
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

    private sealed class HttpContextFeature : IHttpContextFeature
    {
        public HttpContext HttpContext { get; set; }
    }
}
