using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class ReinstatementEligibilityTests : IAsyncLifetime
{
    private readonly Dictionary<string, DomainDischargeCollection> _collections = new()
    {
        ["eligible"] = Collection(1, false),
        ["three discharges"] = Collection(3, false),
        ["already reinstated"] = Collection(1, true),
        ["equivalent request"] = Collection(1, false)
    };

    private ApiHost _host;

    public async Task InitializeAsync()
    {
        var personnelUnit = ObjectId.GenerateNewId().ToString();
        var equivalentAccount = _collections["equivalent request"].AccountId;
        _host = await ApiHost.Start(services =>
            {
                services.AddMock<IAssignmentService>();
                services.AddMock<INotificationsService>();
                services.AddMock<ICommandRequestService>()
                        .Setup(x => x.DoesEquivalentRequestExist(It.Is<DomainCommandRequest>(r => r.Recipient == equivalentAccount)))
                        .Returns(true);
                services.AddMock<IVariablesContext>()
                        .Setup(x => x.GetSingle("UNIT_ID_PERSONNEL"))
                        .Returns(new DomainVariableItem { Key = "UNIT_ID_PERSONNEL", Item = personnelUnit });
                services.AddMock<IUnitsContext>().Setup(x => x.GetSingle(personnelUnit)).Returns(new DomainUnit { Id = personnelUnit });
                services.AddSingleton<IDischargeContext, DischargeContext>();
            }
        );
        await Discharges().InsertManyAsync(_collections.Values);
        await _host.Database.GetCollection<DomainAccount>("accounts")
                   .InsertManyAsync(_collections.Values.Select(x => new DomainAccount { Id = x.AccountId, MembershipState = MembershipState.Discharged }));
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private static DomainDischargeCollection Collection(int discharges, bool reinstated)
    {
        return new DomainDischargeCollection
        {
            Id = ObjectId.GenerateNewId().ToString(),
            AccountId = ObjectId.GenerateNewId().ToString(),
            Name = "Pte.Reed.S",
            Reinstated = reinstated,
            Discharges = Enumerable.Range(0, discharges).Select(_ => new DomainDischarge { Reason = "zx" }).ToList()
        };
    }

    private IMongoCollection<DomainDischargeCollection> Discharges() => _host.Database.GetCollection<DomainDischargeCollection>("discharges");

    private async Task<HttpStatusCode> Reinstate(string key, params string[] roles)
    {
        var response = await _host.As(ObjectId.GenerateNewId().ToString(), roles).PostAsync($"/discharges/reinstate/{_collections[key].Id}", null);
        return response.StatusCode;
    }

    private async Task<MembershipState> StoredState(string key)
    {
        var accountId = _collections[key].AccountId;
        return (await _host.Database.GetCollection<DomainAccount>("accounts").Find(x => x.Id == accountId).SingleAsync()).MembershipState;
    }

    private async Task<bool> StoredReinstated(string key)
    {
        var id = _collections[key].Id;
        return (await Discharges().Find(x => x.Id == id).SingleAsync()).Reinstated;
    }

    [Theory]
    [InlineData(Permissions.Nco)]
    [InlineData(Permissions.Recruiter)]
    public async Task A_discharges_viewer_without_personnel_is_denied_and_nothing_changes(string role)
    {
        (await Reinstate("eligible", Permissions.Member, role)).Should().Be(HttpStatusCode.Forbidden);

        (await StoredReinstated("eligible")).Should().BeFalse();
        (await StoredState("eligible")).Should().Be(MembershipState.Discharged);
    }

    [Theory]
    [InlineData("three discharges")]
    [InlineData("already reinstated")]
    [InlineData("equivalent request")]
    public async Task An_ineligible_membership_is_refused_for_personnel_and_the_account_stays_discharged(string key)
    {
        (await Reinstate(key, Permissions.Member, Permissions.Personnel)).Should().Be(HttpStatusCode.BadRequest);

        (await StoredState(key)).Should().Be(MembershipState.Discharged);
    }

    [Fact]
    public async Task Personnel_reinstates_an_eligible_membership()
    {
        (await Reinstate("eligible", Permissions.Member, Permissions.Personnel)).Should().Be(HttpStatusCode.OK);

        (await StoredReinstated("eligible")).Should().BeTrue();
        (await StoredState("eligible")).Should().Be(MembershipState.Member);
    }
}
