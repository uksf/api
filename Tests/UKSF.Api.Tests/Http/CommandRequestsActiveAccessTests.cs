using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class CommandRequestsActiveAccessTests : IAsyncLifetime
{
    private const string DischargeReason = "zx-active-discharge-reason";
    private readonly string _commandId = ObjectId.GenerateNewId().ToString();
    private readonly string _personnelId = ObjectId.GenerateNewId().ToString();
    private readonly string _personnelUnitId = ObjectId.GenerateNewId().ToString();
    private readonly string _requestId = ObjectId.GenerateNewId().ToString();
    private Mock<ICommandRequestService> _requests;
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                _requests = services.AddMock<ICommandRequestService>();
                services.AddMock<ICommandRequestCompletionService>();
                services.AddMock<INotificationsService>();
                services.AddMock<IRanksService>();
                services.AddMock<ILoaService>();
                services.AddMock<IChainOfCommandService>();
                services.AddMock<IMedicAttachmentService>();
                services.AddSingleton<IUnitsContext, UnitsContext>();
                services.AddSingleton<ICommandRequestContext, CommandRequestContext>();
                services.AddSingleton<IVariablesContext, VariablesContext>();
                services.AddScoped<IAccountService, AccountService>();
            }
        );
        await _host.Database.GetCollection<DomainAccount>("accounts")
                   .InsertManyAsync([new DomainAccount { Id = _commandId }, new DomainAccount { Id = _personnelId }]);
        await _host.Database.GetCollection<DomainVariableItem>("variables")
                   .InsertOneAsync(new DomainVariableItem { Key = "UNIT_ID_PERSONNEL", Item = _personnelUnitId });
        await _host.Database.GetCollection<DomainUnit>("units")
        .InsertOneAsync(
            new DomainUnit
            {
                Id = _personnelUnitId,
                Name = "Personnel",
                Members = [_personnelId]
            }
        );
        await _host.Database.GetCollection<DomainCommandRequest>("commandRequests")
                   .InsertOneAsync(
                       new DomainCommandRequest
                       {
                           Id = _requestId,
                           Type = CommandRequestType.Discharge,
                           Reason = DischargeReason,
                           DateCreated = DateTime.UtcNow.AddDays(-2),
                           DisplayRecipient = "Cpl.Fenwick.A",
                           Recipient = ObjectId.GenerateNewId().ToString(),
                           Requester = ObjectId.GenerateNewId().ToString(),
                           Reviews = new Dictionary<string, ReviewState> { [ObjectId.GenerateNewId().ToString()] = ReviewState.Pending }
                       }
                   );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private async Task<(string Body, JsonElement Item)> GetActive(string viewerId, params string[] roles)
    {
        var response = await _host.As(viewerId, roles).GetAsync("/commandrequests");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var item = JsonDocument.Parse(body).RootElement.GetProperty("otherRequests").EnumerateArray().Single();
        return (body, item);
    }

    [Fact]
    public async Task A_command_viewer_without_discharge_reason_access_receives_no_reason_in_any_field()
    {
        var (body, item) = await GetActive(_commandId, Permissions.Member, Permissions.Command);

        body.Should().NotContain(DischargeReason);
        item.GetProperty("displayReason").ValueKind.Should().Be(JsonValueKind.Null);
        item.GetProperty("data").GetProperty("reason").ValueKind.Should().Be(JsonValueKind.Null);
        item.GetProperty("reasonHidden").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task A_viewer_with_discharge_reason_access_still_receives_the_reason()
    {
        var (_, item) = await GetActive(_commandId, Permissions.Member, Permissions.Command, Permissions.Personnel);

        item.GetProperty("displayReason").GetString().Should().Be(DischargeReason);
        item.GetProperty("data").GetProperty("reason").GetString().Should().Be(DischargeReason);
        item.GetProperty("reasonHidden").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task An_override_by_a_command_member_outside_personnel_is_denied_and_persists_nothing()
    {
        var response = await _host.As(_commandId, Permissions.Member, Permissions.Command)
                                  .PatchAsJsonAsync($"/commandrequests/{_requestId}", new { reviewState = (int)ReviewState.Approved, overriden = true });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _requests.Verify(x => x.SetRequestOverride(It.IsAny<DomainCommandRequest>(), It.IsAny<ReviewState>(), It.IsAny<string>()), Times.Never);
        _requests.Verify(x => x.SetRequestReviewState(It.IsAny<DomainCommandRequest>(), It.IsAny<string>(), It.IsAny<ReviewState>()), Times.Never);
    }

    [Fact]
    public async Task An_override_by_a_personnel_member_on_a_request_older_than_a_day_is_applied()
    {
        var response = await _host.As(_personnelId, Permissions.Member, Permissions.Command)
                                  .PatchAsJsonAsync($"/commandrequests/{_requestId}", new { reviewState = (int)ReviewState.Approved, overriden = true });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _requests.Verify(x => x.SetRequestOverride(It.Is<DomainCommandRequest>(r => r.Id == _requestId), ReviewState.Approved, _personnelId), Times.Once);
    }
}
