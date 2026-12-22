using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class CommandRequestResolutionRaceTests : IAsyncLifetime
{
    private readonly string _approver = ObjectId.GenerateNewId().ToString();
    private readonly string _blocker = ObjectId.GenerateNewId().ToString();
    private readonly string _loaId = ObjectId.GenerateNewId().ToString();
    private readonly string _otherReviewer = ObjectId.GenerateNewId().ToString();
    private readonly string _voter = ObjectId.GenerateNewId().ToString();
    private readonly RecordingNotifications _notifications = new();
    private ApiHost _host;
    private GatedLoa _gate;
    private Func<Task> _compete = () => Task.CompletedTask;

    public async Task InitializeAsync()
    {
        Mock<ICommandRequestsClient> clients = new();
        clients.Setup(x => x.ReceiveRequestUpdate()).Returns(Task.CompletedTask);
        Mock<IHubContext<CommandRequestsHub, ICommandRequestsClient>> hub = new();
        hub.Setup(x => x.Clients.All).Returns(clients.Object);
        _host = await ApiHost.Start(services =>
            {
                services.AddSingleton<ICommandRequestContext, CommandRequestContext>();
                services.AddSingleton<ICommandRequestArchiveContext, CommandRequestArchiveContext>();
                services.AddSingleton<ILoaContext, LoaContext>();
                services.AddSingleton<IUnitsContext, UnitsContext>();
                services.AddSingleton<IVariablesContext, VariablesContext>();
                services.AddSingleton<LoaService>();
                services.AddSingleton<ILoaService>(sp => _gate = new GatedLoa(sp.GetRequiredService<LoaService>(), () => _compete()));
                services.AddTransient<ICommandRequestService, CommandRequestService>();
                services.AddTransient<ICommandRequestCompletionService, CommandRequestCompletionService>();
                services.AddScoped<IAccountService, AccountService>();
                services.AddSingleton<INotificationsService>(_notifications);
                services.AddSingleton(hub.Object);
                services.AddSingleton(new Mock<IRanksService>().Object);
                services.AddSingleton(new Mock<IChainOfCommandService>().Object);
                services.AddSingleton(new Mock<IAssignmentService>().Object);
                services.AddSingleton(new Mock<IDischargeContext>().Object);
                services.AddSingleton(new Mock<IUnitsService>().Object);
                services.AddSingleton(new Mock<IMedicAttachmentService>().Object);
            }
        );
        await _host.Database.GetCollection<DomainAccount>("accounts")
                   .InsertManyAsync(
                       [
                           new DomainAccount
                           {
                               Id = _approver,
                               Firstname = "Ada",
                               Lastname = "Approver"
                           },
                           new DomainAccount
                           {
                               Id = _blocker,
                               Firstname = "Bea",
                               Lastname = "Blocker"
                           },
                           new DomainAccount
                           {
                               Id = _voter,
                               Firstname = "Vic",
                               Lastname = "Voter"
                           }
                       ]
                   );
        await _host.Database.GetCollection<DomainLoa>("loas")
        .InsertOneAsync(
            new DomainLoa
            {
                Id = _loaId,
                Recipient = _voter,
                State = LoaReviewState.Pending,
                Reason = "zx-race-loa-reason"
            }
        );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Opposing_overrides_leave_one_decision()
    {
        var requestId = await Seed(ReviewState.Pending, ReviewState.Pending);
        var second = Client(_blocker);
        _compete = () => second.PatchAsJsonAsync($"/commandrequests/{requestId}", new { reviewState = (int)ReviewState.Rejected, overriden = true });

        var first = await Client(_approver)
            .PatchAsJsonAsync($"/commandrequests/{requestId}", new { reviewState = (int)ReviewState.Approved, overriden = true });

        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        await AssertSingleDecision(requestId);
    }

    [Fact]
    public async Task An_override_against_the_final_vote_leaves_one_decision()
    {
        var requestId = await Seed(ReviewState.Pending, ReviewState.Approved);
        var second = Client(_blocker);
        _compete = () => second.PatchAsJsonAsync($"/commandrequests/{requestId}", new { reviewState = (int)ReviewState.Rejected, overriden = true });

        var vote = await Client(_voter, superadmin: false)
            .PatchAsJsonAsync($"/commandrequests/{requestId}", new { reviewState = (int)ReviewState.Approved, overriden = false });

        vote.StatusCode.Should().Be(HttpStatusCode.OK, await vote.Content.ReadAsStringAsync());
        await AssertSingleDecision(requestId);
    }

    private async Task AssertSingleDecision(string requestId)
    {
        var archived = await _host.Database.GetCollection<DomainCommandRequest>("commandRequestsArchive").Find(x => x.Id == requestId).SingleAsync();
        var loa = await _host.Database.GetCollection<DomainLoa>("loas").Find(x => x.Id == _loaId).SingleAsync();
        var applied = loa.State == LoaReviewState.Approved ? ReviewState.Approved : ReviewState.Rejected;
        archived.Outcome.Should().Be(applied);
        if (archived.OverriddenState is ReviewState.Approved or ReviewState.Rejected)
        {
            archived.OverriddenState.Should().Be(applied);
            archived.OverriddenBy.Should().Be(applied == ReviewState.Approved ? _approver : _blocker);
        }
        else
        {
            applied.Should().Be(ReviewState.Approved);
            archived.Reviews[_voter].Should().Be(ReviewState.Approved);
        }

        if (archived.OverriddenBy is null)
        {
            _notifications.Added.Should().BeEmpty();
        }
        else
        {
            var winnerName = archived.OverriddenBy == _approver ? "Approver.A" : "Blocker.B";
            _notifications.Added.Should().OnlyContain(x => x.Actor == winnerName);
        }

        (await _host.Database.GetCollection<DomainCommandRequest>("commandRequests").CountDocumentsAsync(x => x.Id == requestId)).Should().Be(0);
    }

    private async Task<string> Seed(ReviewState voter, ReviewState other)
    {
        var request = new DomainCommandRequest
        {
            Type = CommandRequestType.Loa,
            Value = _loaId,
            DisplayFrom = "2026-08-01",
            DisplayValue = "2026-08-05",
            DisplayRecipient = "Voter.V",
            Reason = "zx-race-loa-reason",
            Recipient = _voter,
            Reviews = new Dictionary<string, ReviewState> { [_voter] = voter, [_otherReviewer] = other }
        };
        await _host.Database.GetCollection<DomainCommandRequest>("commandRequests").InsertOneAsync(request);
        await _host.Database.GetCollection<DomainLoa>("loas")
                   .UpdateOneAsync(x => x.Id == _loaId, Builders<DomainLoa>.Update.Set(x => x.State, LoaReviewState.Pending));
        _notifications.Added.Clear();
        _gate?.Reset();
        return request.Id;
    }

    private HttpClient Client(string accountId, bool superadmin = true)
    {
        var client = superadmin
            ? _host.As(accountId, Permissions.Member, Permissions.Command, Permissions.Superadmin)
            : _host.As(accountId, Permissions.Member, Permissions.Command);
        client.Timeout = TimeSpan.FromSeconds(15);
        return client;
    }

    private sealed class GatedLoa(LoaService inner, Func<Task> compete) : ILoaService
    {
        private int _fired;

        public IEnumerable<DomainLoa> Get(List<string> ids) => inner.Get(ids);

        public Task<string> Add(UKSF.Api.Models.Request.CreateLoaRequest createLoaRequest, string recipient, string reason) =>
            inner.Add(createLoaRequest, recipient, reason);

        public async Task SetLoaState(string id, LoaReviewState state)
        {
            await inner.SetLoaState(id, state);
            if (Interlocked.Exchange(ref _fired, 1) == 0)
            {
                await compete();
            }
        }

        public bool IsLoaCovered(string id, DateTime eventStart) => inner.IsLoaCovered(id, eventStart);

        public void Reset()
        {
            _fired = 0;
        }
    }

    private sealed class RecordingNotifications : INotificationsService
    {
        public ConcurrentBag<DomainNotification> Added { get; } = [];

        public void Add(DomainNotification notification)
        {
            if (notification is not null)
            {
                Added.Add(notification);
            }
        }

        public void SendTeamspeakNotification(IEnumerable<int> clientDbIds, string rawMessage) { }
        public IEnumerable<DomainNotification> GetNotificationsForContext() => [];
        public Task MarkNotificationsAsRead(List<string> ids) => Task.CompletedTask;
        public Task Delete(List<string> ids) => Task.CompletedTask;
    }
}
