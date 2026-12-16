using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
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

public sealed class CommandRequestVoteRaceTests : IAsyncLifetime
{
    private readonly string _loaId = ObjectId.GenerateNewId().ToString();
    private readonly string _other = ObjectId.GenerateNewId().ToString();
    private readonly string _left = ObjectId.GenerateNewId().ToString();
    private readonly string _right = ObjectId.GenerateNewId().ToString();
    private readonly CommandRequestVoteGate _gate = new();
    private ApiHost _host;
    private Func<Task> _signalr = () => Task.CompletedTask;

    public async Task InitializeAsync()
    {
        Mock<ICommandRequestsClient> clients = new();
        clients.Setup(x => x.ReceiveRequestUpdate()).Returns(() => _signalr());
        Mock<IHubContext<CommandRequestsHub, ICommandRequestsClient>> hub = new();
        hub.Setup(x => x.Clients.All).Returns(clients.Object);
        _host = await ApiHost.Start(services =>
            {
                services.AddSingleton<CommandRequestContext>();
                services.AddSingleton<ICommandRequestContext>(sp => Gate(sp.GetRequiredService<CommandRequestContext>()));
                services.AddSingleton<ICommandRequestArchiveContext, CommandRequestArchiveContext>();
                services.AddSingleton<ILoaContext, LoaContext>();
                services.AddSingleton<IUnitsContext, UnitsContext>();
                services.AddSingleton<IVariablesContext, VariablesContext>();
                services.AddSingleton<LoaService>();
                services.AddSingleton<ILoaService>(sp => new GatedLoaService(sp.GetRequiredService<LoaService>(), _gate));
                services.AddTransient<ICommandRequestService, CommandRequestService>();
                services.AddTransient<ICommandRequestCompletionService, CommandRequestCompletionService>();
                services.AddScoped<IAccountService, AccountService>();
                services.AddSingleton(new Mock<INotificationsService>().Object);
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
                           Account(_left, "Left"),
                           Account(_right, "Right"),
                           Account(_other, "Other")
                       ]
                   );
        await _host.Database.GetCollection<DomainLoa>("loas")
        .InsertOneAsync(
            new DomainLoa
            {
                Id = _loaId,
                Recipient = _other,
                State = LoaReviewState.Pending,
                Reason = "zx-vote-race"
            }
        );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Simultaneous_approvals_resolve_once()
    {
        var requestId = await Seed(_left, ReviewState.Pending, _right, ReviewState.Pending);
        _gate.ReadTarget = 4;

        var left = Client(_left).PatchAsJsonAsync($"/commandrequests/{requestId}", Body(ReviewState.Approved));
        var right = Client(_right).PatchAsJsonAsync($"/commandrequests/{requestId}", Body(ReviewState.Approved));
        var responses = await Task.WhenAll(left, right);

        responses.Should().OnlyContain(x => x.StatusCode == HttpStatusCode.OK, "a stored approval must not be rejected as already resolved");
        await AssertDecision(requestId, ReviewState.Approved, 1);
        var archived = await _host.Database.GetCollection<DomainCommandRequest>("commandRequestsArchive").Find(x => x.Id == requestId).SingleAsync();
        archived.Reviews[_left].Should().Be(ReviewState.Approved);
        archived.Reviews[_right].Should().Be(ReviewState.Approved);
    }

    [Fact]
    public async Task A_non_final_vote_does_not_apply_the_other_winner_again()
    {
        var requestId = await Seed(_left, ReviewState.Pending, _right, ReviewState.Pending);
        _gate.PauseAfterWrite = 1;
        _gate.PauseFirstApply = true;
        var left = Client(_left).PatchAsJsonAsync($"/commandrequests/{requestId}", Body(ReviewState.Approved));
        await Wait(_gate.WritePaused, "left approval did not reach the stored write");
        var right = Client(_right).PatchAsJsonAsync($"/commandrequests/{requestId}", Body(ReviewState.Approved));
        await Wait(_gate.ApplyPaused, "winning approval did not enter apply");

        _gate.ReleaseWrite.TrySetResult();
        var leftResponse = await left;
        _gate.ReleaseApply.TrySetResult();
        var rightResponse = await right;

        rightResponse.StatusCode.Should().Be(HttpStatusCode.OK, await rightResponse.Content.ReadAsStringAsync());
        leftResponse.StatusCode.Should().Be(HttpStatusCode.OK, await leftResponse.Content.ReadAsStringAsync());
        await AssertDecision(requestId, ReviewState.Approved, 1);
    }

    [Fact]
    public async Task A_failed_later_apply_does_not_clear_the_winner()
    {
        var requestId = await Seed(_left, ReviewState.Pending, _right, ReviewState.Pending);
        _gate.PauseAfterWrite = 1;
        _gate.PauseFirstApply = true;
        _gate.ThrowOnLaterApply = true;
        var left = Client(_left).PatchAsJsonAsync($"/commandrequests/{requestId}", Body(ReviewState.Approved));
        await Wait(_gate.WritePaused, "left approval did not reach the stored write");
        var right = Client(_right).PatchAsJsonAsync($"/commandrequests/{requestId}", Body(ReviewState.Approved));
        await Wait(_gate.ApplyPaused, "winning approval did not enter apply");

        _gate.ReleaseWrite.TrySetResult();
        var leftResponse = await left;
        _gate.ReleaseApply.TrySetResult();
        var rightResponse = await right;

        leftResponse.StatusCode.Should().Be(HttpStatusCode.OK, await leftResponse.Content.ReadAsStringAsync());
        rightResponse.StatusCode.Should().Be(HttpStatusCode.OK, await rightResponse.Content.ReadAsStringAsync());
        await AssertDecision(requestId, ReviewState.Approved, 1);
    }

    [Fact]
    public async Task A_signalr_failure_leaves_the_recorded_vote()
    {
        var requestId = await Seed(_left, ReviewState.Pending, _right, ReviewState.Pending);
        _signalr = () => throw new InvalidOperationException("signalr down");

        var response = await Client(_left).PatchAsJsonAsync($"/commandrequests/{requestId}", Body(ReviewState.Approved));

        var stored = await Live(requestId);
        stored.Reviews[_left].Should().Be(ReviewState.Approved, await response.Content.ReadAsStringAsync());
        stored.Outcome.Should().BeNull();
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _gate.Effects.Should().Be(0, "a non-final vote must not apply an effect");
    }

    [Fact]
    public async Task An_approval_during_rollback_cannot_apply_a_failed_rejection()
    {
        var id = await Seed(_left, ReviewState.Pending, _right, ReviewState.Pending);
        _gate.ThrowNextApply = true;
        _gate.PauseAfterWrite = 2;
        var reject = Client(_left).PatchAsJsonAsync($"/commandrequests/{id}", Body(ReviewState.Rejected));
        await Wait(_gate.WritePaused, "the failed rejection did not reopen the request");
        var approve = await Client(_right).PatchAsJsonAsync($"/commandrequests/{id}", Body(ReviewState.Approved));
        _gate.ReleaseWrite.TrySetResult();
        var rejection = await reject;

        rejection.StatusCode.Should().Be(HttpStatusCode.BadRequest, await rejection.Content.ReadAsStringAsync());
        approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());
        _gate.Effects.Should().Be(0, "an approval must not apply a rejection that failed");
        var open = await Live(id);
        open.Reviews[_left].Should().Be(ReviewState.Pending);
        open.Reviews[_right].Should().Be(ReviewState.Approved);
        open.Outcome.Should().BeNull();
    }

    [Fact]
    public async Task A_failed_effect_can_be_retried()
    {
        var requestId = await Seed(_left, ReviewState.Pending);
        _gate.ThrowNextApply = true;
        var first = await Client(_left).PatchAsJsonAsync($"/commandrequests/{requestId}", Body(ReviewState.Approved));
        first.StatusCode.Should().Be(HttpStatusCode.BadRequest, await first.Content.ReadAsStringAsync());
        var open = await Live(requestId);
        open.Outcome.Should().BeNull();
        open.Reviews[_left].Should().Be(ReviewState.Pending);

        _gate.ThrowOnLaterApply = false;
        var retry = await Client(_left).PatchAsJsonAsync($"/commandrequests/{requestId}", Body(ReviewState.Approved));

        retry.StatusCode.Should().Be(HttpStatusCode.OK, await retry.Content.ReadAsStringAsync());
        await AssertDecision(requestId, ReviewState.Approved, 1);
    }

    private async Task AssertDecision(string requestId, ReviewState outcome, int applies)
    {
        var archived = await _host.Database.GetCollection<DomainCommandRequest>("commandRequestsArchive").Find(x => x.Id == requestId).SingleOrDefaultAsync();
        archived.Should().NotBeNull($"request {requestId} was not archived after {_gate.Effects} effect(s)");
        var loa = await _host.Database.GetCollection<DomainLoa>("loas").Find(x => x.Id == _loaId).SingleAsync();
        archived.Outcome.Should().Be(outcome);
        loa.State.Should().Be(outcome == ReviewState.Approved ? LoaReviewState.Approved : LoaReviewState.Rejected);
        _gate.Effects.Should().Be(applies, $"effect applied {_gate.Effects} times for {requestId}");
        (await _host.Database.GetCollection<DomainCommandRequest>("commandRequests").CountDocumentsAsync(x => x.Id == requestId)).Should().Be(0);
    }

    private async Task<string> Seed(string left, ReviewState leftState, string right = null, ReviewState rightState = ReviewState.Pending)
    {
        var reviews = new Dictionary<string, ReviewState> { [left] = leftState };
        if (right is not null)
        {
            reviews[right] = rightState;
        }

        var request = new DomainCommandRequest
        {
            Type = CommandRequestType.Loa,
            Value = _loaId,
            DisplayFrom = "2026-08-01",
            DisplayValue = "2026-08-05",
            DisplayRecipient = "Other.O",
            Reason = "zx-vote-race",
            Recipient = _other,
            Reviews = reviews
        };
        await _host.Database.GetCollection<DomainCommandRequest>("commandRequests").InsertOneAsync(request);
        await _host.Database.GetCollection<DomainLoa>("loas")
                   .UpdateOneAsync(x => x.Id == _loaId, Builders<DomainLoa>.Update.Set(x => x.State, LoaReviewState.Pending));
        _gate.Reset();
        _signalr = () => Task.CompletedTask;
        return request.Id;
    }

    private Task<DomainCommandRequest> Live(string requestId)
    {
        return _host.Database.GetCollection<DomainCommandRequest>("commandRequests").Find(x => x.Id == requestId).SingleAsync();
    }

    private HttpClient Client(string accountId)
    {
        var client = _host.As(accountId, Permissions.Member, Permissions.Command);
        client.Timeout = TimeSpan.FromSeconds(15);
        return client;
    }

    private ICommandRequestContext Gate(CommandRequestContext inner)
    {
        var proxy = DispatchProxy.Create<ICommandRequestContext, GatedCommandRequestContext>();
        var gated = (GatedCommandRequestContext)(object)proxy;
        gated.Inner = inner;
        gated.Gate = _gate;
        return proxy;
    }

    private static object Body(ReviewState state)
    {
        return new { reviewState = (int)state, overriden = false };
    }

    private static DomainAccount Account(string id, string name)
    {
        return new DomainAccount
        {
            Id = id,
            Firstname = name,
            Lastname = "Voter"
        };
    }

    private static async Task Wait(TaskCompletionSource source, string reason)
    {
        var completed = await Task.WhenAny(source.Task, Task.Delay(TimeSpan.FromSeconds(8)));
        if (completed != source.Task)
        {
            throw new TimeoutException(reason);
        }
    }
}
