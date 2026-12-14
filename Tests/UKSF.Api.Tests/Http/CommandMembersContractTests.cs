using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using UKSF.Api.Core;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Mappers;
using UKSF.Api.Queries;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class CommandMembersContractTests : IAsyncLifetime
{
    private readonly string _attachedId = ObjectId.GenerateNewId().ToString();
    private readonly string _plainId = ObjectId.GenerateNewId().ToString();
    private readonly string _troopId = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                services.AddScoped<IGetCommandMembersPagedQuery, GetCommandMembersPagedQuery>();
                services.AddSingleton<ICommandMemberMapper, CommandMemberMapper>();
            }
        );
        var database = _host.Database;
        await database.GetCollection<DomainRank>("ranks").InsertOneAsync(new DomainRank { Name = "Sergeant", Abbreviation = "Sgt" });
        await database.GetCollection<DomainRole>("roles").InsertOneAsync(new DomainRole { Name = "Rifleman" });
        await database.GetCollection<DomainUnit>("units")
        .InsertOneAsync(
            new DomainUnit
            {
                Id = _troopId,
                Name = "1 Troop",
                Parent = ObjectId.Empty.ToString(),
                Members = [_attachedId, _plainId]
            }
        );
        await database.GetCollection<DomainAccount>("accounts")
                      .InsertManyAsync(
                          [
                              Member(_attachedId, "Holloway", "NL", _troopId),
                              Member(_plainId, "Abbott", "GB", null)
                          ]
                      );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private static DomainAccount Member(string id, string lastname, string nation, string attachedTroop)
    {
        return new DomainAccount
        {
            Id = id,
            Firstname = "Peter",
            Lastname = lastname,
            Nation = nation,
            AttachedTroop = attachedTroop,
            MembershipState = MembershipState.Member,
            Rank = "Sergeant",
            RoleAssignment = "Rifleman",
            UnitAssignment = "1 Troop"
        };
    }

    [Fact]
    public async Task Members_page_carries_stored_nation_and_attached_troop_as_camel_case_json()
    {
        var client = _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command);

        var response = await client.GetAsync("/command/members?page=1&pageSize=15&sortDirection=1");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var members = JsonDocument.Parse(body).RootElement.GetProperty("data").EnumerateArray().ToDictionary(x => x.GetProperty("id").GetString());
        members.Keys.Should().BeEquivalentTo(_attachedId, _plainId);
        members[_attachedId].GetProperty("nation").GetString().Should().Be("NL");
        members[_attachedId].GetProperty("attachedTroop").GetString().Should().Be(_troopId);
        members[_plainId].GetProperty("nation").GetString().Should().Be("GB");
        members[_plainId].GetProperty("attachedTroop").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_member_without_command_is_forbidden()
    {
        HttpClient client = _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member);

        var response = await client.GetAsync("/command/members?page=1");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
