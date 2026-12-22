using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Core.Signalr.Clients;
using UKSF.Api.Core.Signalr.Hubs;
using UKSF.Api.EventHandlers;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

[Collection("access-fixes")]
public sealed class NotificationPrivacyTests : IAsyncLifetime
{
    private const string ApplicantReply = "zx-applicant-reply-secret";
    private const string InternalReply = "zx-internal-reply-secret";
    private const string ExistingQuote = "zx-existing-quoted-secret";
    private const string ApplicantName = "zx-edit-applicant";
    private readonly string _applicantId = ObjectId.GenerateNewId().ToString();
    private readonly string _posterId = ObjectId.GenerateNewId().ToString();
    private readonly string _recruiterId = ObjectId.GenerateNewId().ToString();
    private readonly string _applicantThread = ObjectId.GenerateNewId().ToString();
    private readonly string _internalThread = ObjectId.GenerateNewId().ToString();
    private readonly List<string> _emails = [];
    private readonly List<string> _teamspeak = [];
    private readonly List<string> _signalr = [];
    private bool _recruiterActive = true;
    private ApiHost _host;
    private EventBus _bus;

    public async Task InitializeAsync()
    {
        _bus = new EventBus();
        var hubClient = new Mock<INotificationsClient>();
        hubClient.Setup(x => x.ReceiveNotification(It.IsAny<object>())).Callback<object>(payload => _signalr.Add(payload?.ToString()));
        var clients = new Mock<IHubClients<INotificationsClient>>();
        clients.Setup(x => x.Group(It.IsAny<string>())).Returns(hubClient.Object);
        var hub = new Mock<IHubContext<NotificationHub, INotificationsClient>>();
        hub.Setup(x => x.Clients).Returns(clients.Object);
        var email = new Mock<ISendTemplatedEmailCommand>();
        email.Setup(x => x.ExecuteAsync(It.IsAny<SendTemplatedEmailCommandArgs>()))
             .Callback<SendTemplatedEmailCommandArgs>(args => _emails.Add(string.Join(" ", args.Substitutions.Values)))
             .Returns(Task.CompletedTask);

        _host = await ApiHost.Start(services =>
            {
                var variables = new Mock<IVariablesService>();
                variables.Setup(x => x.GetFeatureState("USE_MEMORY_DATA_CACHE")).Returns(false);
                variables.Setup(x => x.GetFeatureState("NOTIFICATIONS")).Returns(true);
                variables.Setup(x => x.GetVariable(It.IsAny<string>())).Returns(new DomainVariableItem { Item = "" });
                var unitId = ObjectId.GenerateNewId().ToString();
                variables.Setup(x => x.GetVariable("UNIT_ID_PERSONNEL")).Returns(new DomainVariableItem { Item = unitId });
                variables.Setup(x => x.GetVariable("UNIT_ID_MISSIONS")).Returns(new DomainVariableItem { Item = unitId });
                ApiHost.Replace(services, variables.Object);
                ApiHost.Replace<IEventBus>(services, _bus);
                var recruitment = services.AddMock<IRecruitmentService>();
                recruitment.Setup(x => x.IsRecruiter(It.IsAny<DomainAccount>()))
                           .Returns<DomainAccount>(account => account.Id == _posterId || account.Id == _recruiterId && _recruiterActive);
                recruitment.Setup(x => x.IsRecruiterLead()).Returns(false);
                services.AddMock<IChainOfCommandService>();
                services.AddMock<IRanksService>();
                services.AddMock<IUnitsService>();
                services.AddMock<IBoardService>();
                services.AddSingleton<IUnitsContext, UnitsContext>();
                services.AddTransient<IPermissionsService, PermissionsService>();
                services.AddSingleton<INotificationPrivacy, NotificationPrivacy>();
                services.AddSingleton<ICommentThreadContext, CommentThreadContext>();
                services.AddSingleton<IBoardContext, BoardContext>();
                services.AddSingleton<INotificationsContext, NotificationsContext>();
                services.AddScoped<IAccountService, AccountService>();
                services.AddTransient<BoardAccess>();
                services.AddScoped<ICommentThreadAccess, CommentThreadAccess>();
                services.AddSingleton<ICommentThreadService, CommentThreadService>();
                services.AddMock<IObjectIdConversionService>().Setup(x => x.ConvertObjectIds(It.IsAny<string>())).Returns<string>(text => text);
                services.AddSingleton<IOptions<AppSettings>>(
                    Options.Create(new AppSettings { WebUrl = "https://uk-sf.co.uk", Emails = new AppSettings.EmailsConfig { UseNewTemplates = true } })
                );
                services.AddSingleton(email.Object);
                services.AddSingleton(hub.Object);
                services.AddSingleton<INotificationsService, NotificationsService>();
            }
        );
        _bus.AsObservable()
            .SubscribeWithAsyncNext<TeamspeakMessageEventData>(
                (_, data) =>
                {
                    _teamspeak.Add(data.Message);
                    return Task.CompletedTask;
                },
                _ => { }
            );
        new NotificationsEventHandler(_bus, hub.Object, Mock.Of<IUksfLogger>(), _host.Services.GetRequiredService<INotificationPrivacy>()).Init();

        await Accounts()
            .InsertManyAsync(
                [
                    new DomainAccount
                    {
                        Id = _applicantId,
                        MembershipState = MembershipState.Confirmed,
                        Firstname = ApplicantName,
                        Lastname = "Hidden",
                        Application = new DomainApplication
                        {
                            State = ApplicationState.Waiting,
                            Recruiter = _recruiterId,
                            ApplicationCommentThread = _applicantThread,
                            RecruiterCommentThread = _internalThread
                        }
                    },
                    new DomainAccount
                    {
                        Id = _posterId,
                        MembershipState = MembershipState.Member,
                        TeamspeakIdentities = [7],
                        Settings = new AccountSettings()
                    },
                    new DomainAccount
                    {
                        Id = _recruiterId,
                        MembershipState = MembershipState.Member,
                        TeamspeakIdentities = [9],
                        Settings = new AccountSettings()
                    }
                ]
            );
        await Threads()
            .InsertManyAsync(
                [
                    new DomainCommentThread
                    {
                        Id = _applicantThread,
                        Authors = [_recruiterId],
                        Comments = []
                    },
                    new DomainCommentThread
                    {
                        Id = _internalThread,
                        Authors = [_recruiterId],
                        Comments = []
                    }
                ]
            );
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Revoking_a_recruiter_after_an_applicant_reply_removes_the_private_text_from_every_channel()
    {
        await Post(_applicantThread, ApplicantReply);
        await RevokeAndExpectAbsent(ApplicantReply);
    }

    [Fact]
    public async Task Revoking_a_recruiter_after_an_internal_reply_removes_the_private_text_from_every_channel()
    {
        await Post(_internalThread, InternalReply);
        await RevokeAndExpectAbsent(InternalReply);
    }

    [Fact]
    public async Task An_existing_quoted_row_is_not_readable_or_redelivered_after_the_recruiter_is_revoked()
    {
        await Notifications()
        .InsertOneAsync(
            new DomainNotification
            {
                Owner = _recruiterId,
                Message = $"quoted:\n\"{ExistingQuote}\"",
                Quote = ExistingQuote,
                Link = $"/recruitment/{_applicantId}",
                Kind = NotificationKind.NewReply,
                Actor = ApplicantName
            }
        );

        _recruiterActive = false;
        var body = await (await _host.As(_recruiterId, Permissions.Member).GetAsync("/notifications")).Content.ReadAsStringAsync();
        body.Should().Contain("A comment was updated").And.NotContain(ExistingQuote).And.NotContain(ApplicantName).And.NotContain(_applicantId);

        _host.Services.GetRequiredService<INotificationsService>()
        .Add(
            new DomainNotification
            {
                Owner = _recruiterId,
                Message = $"quoted:\n\"{ExistingQuote}\"",
                Quote = ExistingQuote,
                Link = $"/recruitment/{_applicantId}",
                Kind = NotificationKind.NewReply,
                Actor = ApplicantName,
                Subject = ApplicantName
            }
        );
        await Task.Delay(400);

        Joined(_emails, _teamspeak, _signalr)
            .Should()
            .Contain("A comment was updated")
            .And.NotContain(ExistingQuote)
            .And.NotContain(ApplicantName)
            .And.NotContain(_applicantId);
    }

    [Fact]
    public async Task Editing_an_application_assigned_to_a_former_recruiter_sends_no_identifying_alert()
    {
        _recruiterActive = false;

        var response = await _host.As(_applicantId, Permissions.Confirmed)
                                  .PutAsJsonAsync($"/accounts/{_applicantId}/application", new { armaExperience = "edited" });

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        await Task.Delay(400);
        var stored = await Notifications().Find(x => x.Owner == _recruiterId).ToListAsync();
        stored.Should().BeEmpty();
        Joined(_emails, _teamspeak, _signalr).Should().NotContain(ApplicantName).And.NotContain(_applicantId);
    }

    private async Task Post(string threadId, string secret)
    {
        var response = await _host.As(_posterId, Permissions.Member, Permissions.Recruiter)
                                  .PutAsJsonAsync($"/commentthread/{threadId}", new { content = secret });
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        await Task.Delay(400);
    }

    private async Task RevokeAndExpectAbsent(string secret)
    {
        Joined(_emails, _teamspeak, _signalr).Should().Contain("replied to a comment").And.NotContain(secret);
        _recruiterActive = false;
        var body = await (await _host.As(_recruiterId, Permissions.Member).GetAsync("/notifications")).Content.ReadAsStringAsync();
        body.Should().Contain("A comment was updated").And.NotContain(secret);
    }

    private static string Joined(params IEnumerable<string>[] parts) => string.Join(" ", parts.SelectMany(x => x));

    private IMongoCollection<DomainAccount> Accounts() => _host.Database.GetCollection<DomainAccount>("accounts");

    private IMongoCollection<DomainCommentThread> Threads() => _host.Database.GetCollection<DomainCommentThread>("commentThreads");

    private IMongoCollection<DomainNotification> Notifications() => _host.Database.GetCollection<DomainNotification>("notifications");
}
