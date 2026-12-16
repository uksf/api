using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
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

public sealed class CommandRequestReviewTransitionTests : IAsyncLifetime
{
    private readonly string _otherReviewer = ObjectId.GenerateNewId().ToString();
    private readonly string _reviewer = ObjectId.GenerateNewId().ToString();
    private readonly RecordingNotifications _notifications = new();
    private ApiHost _host;
    private string _requestId;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                services.AddSingleton<ICommandRequestContext, CommandRequestContext>();
                services.AddSingleton<ICommandRequestArchiveContext, CommandRequestArchiveContext>();
                services.AddSingleton<IUnitsContext, UnitsContext>();
                services.AddSingleton<IVariablesContext, VariablesContext>();
                services.AddTransient<ICommandRequestService, CommandRequestService>();
                services.AddScoped<IAccountService, AccountService>();
                services.AddSingleton<INotificationsService>(_notifications);
                services.AddSingleton(new Mock<ICommandRequestCompletionService>().Object);
                services.AddSingleton(new Mock<IRanksService>().Object);
                services.AddSingleton(new Mock<ILoaService>().Object);
                services.AddSingleton(new Mock<IChainOfCommandService>().Object);
                services.AddSingleton(new Mock<IMedicAttachmentService>().Object);
            }
        );
        await _host.Database.GetCollection<DomainAccount>("accounts")
        .InsertOneAsync(
            new DomainAccount
            {
                Id = _reviewer,
                Firstname = "Sam",
                Lastname = "Holt"
            }
        );
        _requestId = ObjectId.GenerateNewId().ToString();
        await _host.Database.GetCollection<DomainCommandRequest>("commandRequests")
                   .InsertOneAsync(
                       new DomainCommandRequest
                       {
                           Id = _requestId,
                           Type = CommandRequestType.Promotion,
                           DisplayRecipient = "Pte.Fenwick.A",
                           Recipient = ObjectId.GenerateNewId().ToString(),
                           Reviews = new Dictionary<string, ReviewState> { [_reviewer] = ReviewState.Pending, [_otherReviewer] = ReviewState.Pending }
                       }
                   );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Theory]
    [InlineData(false, "omit")]
    [InlineData(false, "3")]
    [InlineData(false, "99")]
    [InlineData(true, "omit")]
    [InlineData(true, "3")]
    [InlineData(true, "99")]
    public async Task An_omitted_error_or_undefined_review_state_writes_nothing(bool overriden, string state)
    {
        await ResetRequest();
        var flag = overriden ? "true" : "false";
        var body = state == "omit" ? $"{{\"overriden\":{flag}}}" : $"{{\"reviewState\":{state},\"overriden\":{flag}}}";
        var response = await _host.As(_reviewer, Permissions.Member, Permissions.Command, Permissions.Superadmin)
                                  .PatchAsync($"/commandrequests/{_requestId}", new StringContent(body, Encoding.UTF8, "application/json"));

        response.StatusCode.Should().NotBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var stored = await Live();
        stored.Reviews[_reviewer].Should().Be(ReviewState.Pending);
        stored.OverriddenState.Should().BeNull();
        stored.OverriddenBy.Should().BeNull();
        stored.Outcome.Should().BeNull();
        _notifications.Added.Should().BeEmpty();
    }

    [Fact]
    public async Task An_explicit_approval_still_records_the_review()
    {
        await ResetRequest();
        var response = await _host.As(_reviewer, Permissions.Member, Permissions.Command)
                                  .PatchAsync(
                                      $"/commandrequests/{_requestId}",
                                      new StringContent("{\"reviewState\":0,\"overriden\":false}", Encoding.UTF8, "application/json")
                                  );

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await Live()).Reviews[_reviewer].Should().Be(ReviewState.Approved);
    }

    private async Task ResetRequest()
    {
        _notifications.Added.Clear();
        await _host.Database.GetCollection<DomainCommandRequest>("commandRequests")
                   .ReplaceOneAsync(
                       x => x.Id == _requestId,
                       new DomainCommandRequest
                       {
                           Id = _requestId,
                           Type = CommandRequestType.Promotion,
                           DisplayRecipient = "Pte.Fenwick.A",
                           Recipient = ObjectId.GenerateNewId().ToString(),
                           Reviews = new Dictionary<string, ReviewState> { [_reviewer] = ReviewState.Pending, [_otherReviewer] = ReviewState.Pending }
                       }
                   );
    }

    private Task<DomainCommandRequest> Live()
    {
        return _host.Database.GetCollection<DomainCommandRequest>("commandRequests").Find(x => x.Id == _requestId).SingleAsync();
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
