using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Core.Signalr.Clients;
using UKSF.Api.Core.Signalr.Hubs;
using UKSF.Api.EventHandlers;
using UKSF.Api.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Tests.Http;

[Collection("access-fixes")]
public sealed class NotificationDispatchPrivacyTests : IAsyncLifetime
{
    private const string ApplicantName = "zx-dispatch-applicant";
    private readonly string _applicantId = ObjectId.GenerateNewId().ToString();
    private readonly string _recruiterId = ObjectId.GenerateNewId().ToString();
    private IMongoRunner _runner;
    private IMongoDatabase _database;
    private PausingNotifications _notifications;
    private NotificationsService _service;
    private readonly List<string> _emails = [];
    private readonly List<string> _teamspeak = [];
    private readonly List<DomainNotification> _signalr = [];

    public async Task InitializeAsync()
    {
        _runner = TestMongo.Start();
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"notify-{ObjectId.GenerateNewId()}");
        var bus = new EventBus();
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState("USE_MEMORY_DATA_CACHE")).Returns(false);
        variables.Setup(x => x.GetFeatureState("NOTIFICATIONS")).Returns(true);
        variables.Setup(x => x.GetVariable(It.IsAny<string>())).Returns(new DomainVariableItem { Item = "" });
        var factory = new MongoCollectionFactory(_database);
        var accounts = new AccountContext(factory, bus, variables.Object);
        _notifications = new PausingNotifications(factory, bus, variables.Object);
        var recruitment = new Mock<IRecruitmentService>();
        recruitment.Setup(x => x.IsRecruiter(It.IsAny<DomainAccount>())).Returns(true);
        recruitment.Setup(x => x.IsRecruiterLead(It.IsAny<DomainAccount>())).Returns(false);
        var units = new Mock<IUnitsContext>();
        units.Setup(x => x.GetSingle(It.IsAny<string>())).Returns((DomainUnit)null);
        units.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns([]);
        var permissions = new PermissionsService(
            Mock.Of<IRanksService>(),
            units.Object,
            Mock.Of<IChainOfCommandService>(),
            recruitment.Object,
            variables.Object
        );
        var privacy = new NotificationPrivacy(accounts, permissions);
        var email = new Mock<ISendTemplatedEmailCommand>();
        email.Setup(x => x.ExecuteAsync(It.IsAny<SendTemplatedEmailCommandArgs>()))
             .Callback<SendTemplatedEmailCommandArgs>(args => _emails.Add(string.Join(" ", args.Substitutions.Values)))
             .Returns(Task.CompletedTask);
        var hubClient = new Mock<INotificationsClient>();
        hubClient.Setup(x => x.ReceiveNotification(It.IsAny<object>()))
                 .Callback<object>(payload => _signalr.Add((DomainNotification)payload))
                 .Returns(Task.CompletedTask);
        var clients = new Mock<IHubClients<INotificationsClient>>();
        clients.Setup(x => x.Group(It.IsAny<string>())).Returns(hubClient.Object);
        var hub = new Mock<IHubContext<NotificationHub, INotificationsClient>>();
        hub.Setup(x => x.Clients).Returns(clients.Object);
        bus.AsObservable()
           .SubscribeWithAsyncNext<TeamspeakMessageEventData>(
               (_, data) =>
               {
                   _teamspeak.Add(data.Message);
                   return Task.CompletedTask;
               },
               _ => { }
           );
        new NotificationsEventHandler(bus, hub.Object, Mock.Of<IUksfLogger>(), privacy).Init();
        var ids = new Mock<IObjectIdConversionService>();
        ids.Setup(x => x.ConvertObjectIds(It.IsAny<string>())).Returns<string>(text => text);
        _service = new NotificationsService(
            accounts,
            _notifications,
            email.Object,
            hub.Object,
            Mock.Of<IHttpContextService>(),
            ids.Object,
            bus,
            variables.Object,
            Mock.Of<IUksfLogger>(),
            Options.Create(new AppSettings { WebUrl = "https://uk-sf.co.uk", Emails = new AppSettings.EmailsConfig { UseNewTemplates = true } }),
            privacy
        );
        await _database.GetCollection<DomainAccount>("accounts")
        .InsertOneAsync(
            new DomainAccount
            {
                Id = _recruiterId,
                MembershipState = MembershipState.Member,
                Email = "recruiter@uk-sf.co.uk",
                TeamspeakIdentities = [9],
                Settings = new AccountSettings()
            }
        );
    }

    public Task DisposeAsync()
    {
        _runner.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Email_omits_applicant_identity_when_recruiter_access_is_revoked_during_persistence()
    {
        await Prepare();
        await RevokeDuringPersistence();

        Joined(_emails).Should().NotContain(ApplicantName).And.NotContain(_applicantId).And.NotContain($"/recruitment/{_applicantId}");
        Signalr().Message.Should().Be("An application was updated");
        Signalr().Link.Should().BeNull();
        Signalr().Actor.Should().BeNull();
        Signalr().Subject.Should().BeNull();
    }

    [Fact]
    public async Task Teamspeak_omits_applicant_identity_when_recruiter_access_is_revoked_during_persistence()
    {
        await Prepare();
        await RevokeDuringPersistence();

        Joined(_teamspeak).Should().NotContain(ApplicantName).And.NotContain(_applicantId).And.NotContain($"https://uk-sf.co.uk/recruitment/{_applicantId}");
        Signalr().Message.Should().Be("An application was updated");
        Signalr().Link.Should().BeNull();
        Signalr().Actor.Should().BeNull();
        Signalr().Subject.Should().BeNull();
    }

    [Fact]
    public async Task A_current_recruiter_still_receives_the_applicant_identity_on_every_channel()
    {
        await Prepare();
        _notifications.Release();
        _service.Add(Notification());
        await WaitForDispatch();

        Joined(_emails).Should().Contain(ApplicantName).And.Contain($"https://uk-sf.co.uk/recruitment/{_applicantId}");
        Joined(_teamspeak).Should().Contain(ApplicantName).And.Contain($"[url]https://uk-sf.co.uk/recruitment/{_applicantId}[/url]");
        Signalr().Message.Should().Contain(ApplicantName);
        Signalr().Link.Should().Be($"/recruitment/{_applicantId}");
        Signalr().Actor.Should().Be(ApplicantName);
        Signalr().Subject.Should().Be(ApplicantName);
    }

    private async Task Prepare()
    {
        _emails.Clear();
        _teamspeak.Clear();
        _signalr.Clear();
        _notifications.Arm();
        await _database.GetCollection<DomainAccount>("accounts")
                       .UpdateOneAsync(x => x.Id == _recruiterId, Builders<DomainAccount>.Update.Set(x => x.MembershipState, MembershipState.Member));
    }

    private async Task RevokeDuringPersistence()
    {
        _service.Add(Notification());
        await _notifications.Entered.WaitAsync(TimeSpan.FromSeconds(5));
        await _database.GetCollection<DomainAccount>("accounts")
                       .UpdateOneAsync(x => x.Id == _recruiterId, Builders<DomainAccount>.Update.Set(x => x.MembershipState, MembershipState.Discharged));
        _notifications.Release();
        await WaitForDispatch();
    }

    private async Task WaitForDispatch()
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until && (_emails.Count == 0 || _teamspeak.Count == 0 || _signalr.Count == 0))
        {
            await Task.Delay(20);
        }
    }

    private DomainNotification Notification() =>
        new()
        {
            Owner = _recruiterId,
            Kind = NotificationKind.Application,
            Message = $"{ApplicantName} applied",
            Link = $"/recruitment/{_applicantId}",
            Actor = ApplicantName,
            Subject = ApplicantName,
            Detail = ApplicantName
        };

    private DomainNotification Signalr() => _signalr.Should().ContainSingle().Which;

    private static string Joined(IEnumerable<string> values) => string.Join(" ", values);

    private sealed class PausingNotifications(IMongoCollectionFactory factory, IEventBus bus, IVariablesService variables)
        : NotificationsContext(factory, bus, variables)
    {
        private TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Entered => _entered.Task;

        public void Arm()
        {
            _entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void Release() => _release.TrySetResult();

        public override async Task Add(DomainNotification item)
        {
            _entered.TrySetResult();
            await _release.Task;
            await base.Add(item);
        }
    }
}
