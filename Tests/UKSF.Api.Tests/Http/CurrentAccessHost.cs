using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Mappers;
using UKSF.Api.Queries;
using UKSF.Api.Services;
using UKSF.Api.Signalr;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace UKSF.Api.Tests.Http;

public sealed class CurrentAccessHost : IAsyncDisposable
{
    public const string BoardName = "zx-private-board";
    public const string BoardCard = "zx-private-card";
    public const string CommentSecret = "zx-comment-secret";
    public const string RecruitmentDetail = "zx-recruitment-detail";
    public const string RecruitmentActive = "zx-recruitment-active";
    public const string RecruitmentCompleted = "zx-recruitment-completed";
    public const string ServerPassword = "zx-server-password";
    public const string AdminPassword = "zx-admin-password";

    public static readonly string[] StaleRoles =
    [
        Permissions.Member,
        Permissions.Admin,
        Permissions.Superadmin,
        Permissions.Command,
        Permissions.Recruiter,
        Permissions.RecruiterLead,
        Permissions.Servers,
        Permissions.Nco,
        Permissions.Confirmed,
        Permissions.Discharged
    ];

    public readonly string DemotedId = ObjectId.GenerateNewId().ToString();
    public readonly string DischargedId = ObjectId.GenerateNewId().ToString();
    public readonly string AdminId = ObjectId.GenerateNewId().ToString();
    public readonly string ApplicantId = ObjectId.GenerateNewId().ToString();
    public readonly string BoardId = ObjectId.GenerateNewId().ToString();
    public readonly string ThreadId = ObjectId.GenerateNewId().ToString();
    public readonly string DemotedCommentId = ObjectId.GenerateNewId().ToString();
    public readonly string DischargedCommentId = ObjectId.GenerateNewId().ToString();
    public readonly string RequestId = ObjectId.GenerateNewId().ToString();
    public readonly Mock<ICommandRequestService> Requests = new();
    private readonly string _missionsUnitId = ObjectId.GenerateNewId().ToString();
    private readonly string _personnelUnitId = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task Start()
    {
        _host = await ApiHost.Start(services =>
            {
                var variables = new Mock<IVariablesService>();
                variables.Setup(x => x.GetFeatureState(It.IsAny<string>())).Returns(false);
                variables.Setup(x => x.GetVariable("TESTER_ACCOUNT_IDS")).Returns(new DomainVariableItem { Item = "" });
                variables.Setup(x => x.GetVariable("PERMISSIONS_NCO_RANK")).Returns(new DomainVariableItem { Item = "Corporal" });
                variables.Setup(x => x.GetVariable("UNIT_ID_PERSONNEL")).Returns(new DomainVariableItem { Item = _personnelUnitId });
                variables.Setup(x => x.GetVariable("UNIT_ID_MISSIONS")).Returns(new DomainVariableItem { Item = _missionsUnitId });
                ApiHost.Replace(services, variables.Object);

                var recruitment = services.AddMock<IRecruitmentService>();
                var applicant = new Account { Id = ApplicantId };
                recruitment.Setup(x => x.GetApplication(It.IsAny<DomainAccount>()))
                           .Returns(new DetailedApplication { Account = applicant, DisplayName = RecruitmentDetail });
                recruitment.Setup(x => x.GetActiveApplications()).Returns([new ActiveApplication { Account = applicant, Recruiter = RecruitmentActive }]);
                var completed = services.AddMock<IGetCompletedApplicationsPagedQueryHandler>();
                completed.Setup(x => x.ExecuteAsync(It.IsAny<GetCompletedApplicationsPagedQuery>()))
                         .ReturnsAsync(new PagedResult<DomainAccount>(1, [new DomainAccount { Id = ApplicantId }]));
                services.AddMock<ICompletedApplicationMapper>()
                        .Setup(x => x.MapToCompletedApplication(It.IsAny<DomainAccount>()))
                        .Returns(new CompletedApplication { Account = applicant, DisplayName = RecruitmentCompleted });

                services.AddMock<IChainOfCommandService>();
                services.AddMock<IRanksService>();
                services.AddMock<IUnitsService>();
                services.AddMock<ILoaService>();
                services.AddMock<IMedicAttachmentService>();
                services.AddMock<INotificationsService>();
                services.AddSingleton<IUnitsContext, UnitsContext>();
                services.AddSingleton<IBoardContext, BoardContext>();
                services.AddSingleton<ICommentThreadContext, CommentThreadContext>();
                services.AddSingleton<ICommandRequestContext, CommandRequestContext>();
                services.AddSingleton<IVariablesContext, VariablesContext>();
                services.AddScoped<IAccountService, AccountService>();
                services.AddTransient<IPermissionsService, PermissionsService>();
                services.AddTransient<IBoardService, BoardService>();
                services.AddTransient<BoardAccess>();
                services.AddSingleton(new LiveConnections());
                services.AddSingleton(Mock.Of<IHubContext<BoardHub, IBoardClient>>());
                services.AddSingleton(Mock.Of<IHubContext<CommentThreadHub, ICommentThreadClient>>());
                services.AddTransient<LiveDelivery>();
                services.AddScoped<ICommentThreadAccess, CommentThreadAccess>();
                services.AddSingleton<ICommentThreadService, CommentThreadService>();

                Requests.Setup(x => x.GetReviewState(It.IsAny<string>(), It.IsAny<string>())).Returns(ReviewState.Pending);
                Requests.Setup(x => x.SetRequestReviewState(It.IsAny<DomainCommandRequest>(), It.IsAny<string>(), It.IsAny<ReviewState>()))
                        .Returns(Task.CompletedTask);
                Requests.Setup(x => x.SetRequestOverride(It.IsAny<DomainCommandRequest>(), It.IsAny<ReviewState>(), It.IsAny<string>()))
                        .Returns(Task.CompletedTask);
                Requests.Setup(x => x.IsRequestApproved(It.IsAny<DomainCommandRequest>())).Returns(false);
                Requests.Setup(x => x.IsRequestRejected(It.IsAny<DomainCommandRequest>())).Returns(false);
                ApiHost.Replace(services, Requests.Object);
                services.AddMock<ICommandRequestCompletionService>().Setup(x => x.Resolve(It.IsAny<string>())).Returns(Task.CompletedTask);

                var servers = services.AddMock<IGameServersService>();
                servers.Setup(x => x.GetServers()).Returns(() => [Server()]);
                servers.Setup(x => x.GetServer("s1")).Returns(() => Server());
                servers.Setup(x => x.CheckServer(It.IsAny<string>(), It.IsAny<string>())).Returns(() => Server());
                services.AddMock<IGameServerProcessManager>();
                services.AddMock<IMissionsService>();
                services.AddMock<IRptLogService>();
                services.AddMock<IGameServerLaunchService>();
                services.AddMock<IMissionFileAoService>();
            }
        );

        await _host.Database.GetCollection<DomainAccount>("accounts")
                   .InsertManyAsync(
                       [
                           new DomainAccount
                           {
                               Id = DemotedId,
                               MembershipState = MembershipState.Member,
                               Admin = false
                           },
                           new DomainAccount
                           {
                               Id = DischargedId,
                               MembershipState = MembershipState.Discharged,
                               Admin = true,
                               SuperAdmin = true
                           },
                           new DomainAccount
                           {
                               Id = AdminId,
                               MembershipState = MembershipState.Member,
                               Admin = true
                           },
                           new DomainAccount
                           {
                               Id = ApplicantId,
                               MembershipState = MembershipState.Confirmed,
                               Application = new DomainApplication()
                           }
                       ]
                   );
        await _host.Database.GetCollection<DomainUnit>("units")
        .InsertOneAsync(
            new DomainUnit
            {
                Id = _missionsUnitId,
                Members = [DemotedId],
                Name = "Missions"
            }
        );
        await _host.Database.GetCollection<DomainBoard>("boards")
                   .InsertOneAsync(
                       new DomainBoard
                       {
                           Id = BoardId,
                           Name = BoardName,
                           Permissions = new BoardPermissions(),
                           Columns =
                           [
                               new BoardColumn
                               {
                                   Cards =
                                   [
                                       new BoardCard { Title = BoardCard, CommentThreadId = ThreadId }
                                   ]
                               }
                           ]
                       }
                   );
        await _host.Database.GetCollection<DomainCommentThread>("commentThreads")
                   .InsertOneAsync(
                       new DomainCommentThread
                       {
                           Id = ThreadId,
                           BoardId = BoardId,
                           Authors = [],
                           Comments =
                           [
                               new DomainComment
                               {
                                   Id = ObjectId.GenerateNewId().ToString(),
                                   Author = ApplicantId,
                                   Content = CommentSecret
                               },
                               new DomainComment
                               {
                                   Id = DemotedCommentId,
                                   Author = DemotedId,
                                   Content = "own-demoted"
                               },
                               new DomainComment
                               {
                                   Id = DischargedCommentId,
                                   Author = DischargedId,
                                   Content = "own-discharged"
                               }
                           ]
                       }
                   );
        await _host.Database.GetCollection<DomainCommandRequest>("commandRequests")
                   .InsertOneAsync(
                       new DomainCommandRequest
                       {
                           Id = RequestId,
                           Type = CommandRequestType.Role,
                           DisplayRecipient = "Cpl.Fenwick.A",
                           Recipient = ApplicantId,
                           Requester = ApplicantId,
                           DateCreated = DateTime.UtcNow.AddDays(-2),
                           Reviews = new Dictionary<string, ReviewState>
                           {
                               [DemotedId] = ReviewState.Pending,
                               [DischargedId] = ReviewState.Pending,
                               [AdminId] = ReviewState.Pending,
                               [ObjectId.GenerateNewId().ToString()] = ReviewState.Pending
                           }
                       }
                   );
    }

    public HttpClient Stale(string accountId) => _host.As(accountId, StaleRoles);

    public HttpClient CurrentAdmin() => _host.As(AdminId, Permissions.Member);

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private static DomainGameServer Server() =>
        new()
        {
            Id = "s1",
            Name = "Main",
            Password = ServerPassword,
            AdminPassword = AdminPassword
        };
}
