using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class ReinstatementMethodHttpTests : IAsyncLifetime
{
    private readonly string _collectionId = ObjectId.GenerateNewId().ToString();
    private readonly string _accountId = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        var personnelUnit = ObjectId.GenerateNewId().ToString();
        _host = await ApiHost.Start(services =>
            {
                services.AddMock<IAssignmentService>();
                services.AddMock<INotificationsService>();
                services.AddMock<ICommandRequestService>();
                services.AddMock<IVariablesContext>()
                        .Setup(x => x.GetSingle("UNIT_ID_PERSONNEL"))
                        .Returns(new DomainVariableItem { Key = "UNIT_ID_PERSONNEL", Item = personnelUnit });
                services.AddMock<IUnitsContext>().Setup(x => x.GetSingle(personnelUnit)).Returns(new DomainUnit { Id = personnelUnit });
                services.AddSingleton<IDischargeContext, DischargeContext>();
            }
        );
        await Discharges()
        .InsertOneAsync(
            new DomainDischargeCollection
            {
                Id = _collectionId,
                AccountId = _accountId,
                Name = "Pte.Reed.S",
                Discharges = [new DomainDischarge { Reason = "zx" }]
            }
        );
        await _host.Database.GetCollection<DomainAccount>("accounts")
                   .InsertOneAsync(new DomainAccount { Id = _accountId, MembershipState = MembershipState.Discharged });
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private IMongoCollection<DomainDischargeCollection> Discharges() => _host.Database.GetCollection<DomainDischargeCollection>("discharges");

    private HttpClient Personnel() => _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Personnel);

    private async Task<MembershipState> State() =>
        (await _host.Database.GetCollection<DomainAccount>("accounts").Find(x => x.Id == _accountId).SingleAsync()).MembershipState;

    [Fact]
    public async Task Get_reinstatement_changes_nothing()
    {
        var response = await Personnel().GetAsync($"/discharges/reinstate/{_collectionId}");

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed, await response.Content.ReadAsStringAsync());
        (await State()).Should().Be(MembershipState.Discharged);
        (await Discharges().Find(x => x.Id == _collectionId).SingleAsync()).Reinstated.Should().BeFalse();
    }

    [Fact]
    public async Task Personnel_reinstates_with_post_and_an_unauthorized_post_changes_nothing()
    {
        var denied = await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Nco)
                                .PostAsync($"/discharges/reinstate/{_collectionId}", null);
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await State()).Should().Be(MembershipState.Discharged);

        var response = await Personnel().PostAsync($"/discharges/reinstate/{_collectionId}", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await State()).Should().Be(MembershipState.Member);
        (await Discharges().Find(x => x.Id == _collectionId).SingleAsync()).Reinstated.Should().BeTrue();
    }
}
