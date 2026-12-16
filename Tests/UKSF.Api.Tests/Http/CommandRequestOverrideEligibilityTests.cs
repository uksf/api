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

public sealed class CommandRequestOverrideEligibilityTests : IAsyncLifetime
{
    private readonly string _otherReviewerId = ObjectId.GenerateNewId().ToString();
    private readonly string _personnelUnitId = ObjectId.GenerateNewId().ToString();
    private readonly string _soleReviewerId = ObjectId.GenerateNewId().ToString();
    private readonly string _soleRequestId = ObjectId.GenerateNewId().ToString();
    private readonly string _sharedRequestId = ObjectId.GenerateNewId().ToString();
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
        await _host.Database.GetCollection<DomainAccount>("accounts").InsertOneAsync(new DomainAccount { Id = _soleReviewerId });
        await _host.Database.GetCollection<DomainVariableItem>("variables")
                   .InsertOneAsync(new DomainVariableItem { Key = "UNIT_ID_PERSONNEL", Item = _personnelUnitId });
        await _host.Database.GetCollection<DomainUnit>("units")
        .InsertOneAsync(
            new DomainUnit
            {
                Id = _personnelUnitId,
                Name = "Personnel",
                Members = [_soleReviewerId]
            }
        );
        await _host.Database.GetCollection<DomainCommandRequest>("commandRequests")
                   .InsertManyAsync([Request(_soleRequestId, _soleReviewerId), Request(_sharedRequestId, _soleReviewerId, _otherReviewerId)]);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private static DomainCommandRequest Request(string id, params string[] reviewers)
    {
        return new DomainCommandRequest
        {
            Id = id,
            Type = CommandRequestType.Promotion,
            DateCreated = DateTime.UtcNow.AddDays(-2),
            DisplayRecipient = "Pte.Reed.S",
            Recipient = ObjectId.GenerateNewId().ToString(),
            Requester = ObjectId.GenerateNewId().ToString(),
            Reviews = reviewers.ToDictionary(x => x, _ => ReviewState.Pending)
        };
    }

    private System.Net.Http.HttpClient Superadmin() => _host.As(_soleReviewerId, Permissions.Member, Permissions.Command, Permissions.Superadmin);

    [Fact]
    public async Task A_sole_reviewer_cannot_override_their_own_request_even_as_superadmin()
    {
        var response = await Superadmin()
            .PatchAsJsonAsync($"/commandrequests/{_soleRequestId}", new { reviewState = (int)ReviewState.Approved, overriden = true });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _requests.Verify(x => x.SetRequestOverride(It.IsAny<DomainCommandRequest>(), It.IsAny<ReviewState>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task The_listing_offers_override_only_where_another_reviewer_exists()
    {
        var response = await Superadmin().GetAsync("/commandrequests");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        var canOverride = JsonDocument.Parse(body)
                                      .RootElement.GetProperty("myRequests")
                                      .EnumerateArray()
                                      .ToDictionary(x => x.GetProperty("data").GetProperty("id").GetString(), x => x.GetProperty("canOverride").GetBoolean());
        canOverride.Should().BeEquivalentTo(new Dictionary<string, bool> { [_soleRequestId] = false, [_sharedRequestId] = true });
    }

    [Fact]
    public async Task A_superadmin_overrides_a_request_with_another_reviewer()
    {
        var response = await Superadmin()
            .PatchAsJsonAsync($"/commandrequests/{_sharedRequestId}", new { reviewState = (int)ReviewState.Approved, overriden = true });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _requests.Verify(
            x => x.SetRequestOverride(It.Is<DomainCommandRequest>(r => r.Id == _sharedRequestId), ReviewState.Approved, _soleReviewerId),
            Times.Once
        );
    }
}
