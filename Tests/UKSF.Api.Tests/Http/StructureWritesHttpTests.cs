using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Commands;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Mappers;
using UKSF.Api.Queries;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class StructureWritesHttpTests : IAsyncLifetime
{
    private static readonly string RootId = ObjectId.GenerateNewId().ToString();
    private static readonly string ChildId = ObjectId.GenerateNewId().ToString();
    private static readonly string GrandchildId = ObjectId.GenerateNewId().ToString();
    private static readonly string RankId = ObjectId.GenerateNewId().ToString();
    private static readonly string RoleId = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                services.AddMock<IAssignmentService>();
                services.AddMock<INotificationsService>();
                services.AddMock<IUnitsService>();
                services.AddMock<IGetUnitTreeQuery>();
                services.AddMock<IUnitTreeMapper>();
                services.AddMock<IMedicAttachmentService>();
                services.AddSingleton<IUnitsContext, UnitsContext>();
                services.AddSingleton<IRolesContext, RolesContext>();
                services.AddTransient<IUpdateUnitCommandHandler, UpdateUnitCommandHandler>();
            }
        );
        await Units()
            .InsertManyAsync(
                [
                    new DomainUnit
                    {
                        Id = RootId,
                        Name = "Root",
                        Parent = ObjectId.Empty.ToString()
                    },
                    new DomainUnit
                    {
                        Id = ChildId,
                        Name = "Child",
                        Parent = RootId
                    },
                    new DomainUnit
                    {
                        Id = GrandchildId,
                        Name = "Grandchild",
                        Parent = ChildId
                    }
                ]
            );
        await _host.Database.GetCollection<DomainRank>("ranks")
        .InsertOneAsync(
            new DomainRank
            {
                Id = RankId,
                Name = "Private",
                TeamspeakGroup = "1"
            }
        );
        await _host.Database.GetCollection<DomainRole>("roles").InsertOneAsync(new DomainRole { Id = RoleId, Name = "Rifleman" });
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private IMongoCollection<DomainUnit> Units() => _host.Database.GetCollection<DomainUnit>("units");

    private async Task<DomainUnit> StoredUnit(string id) => await Units().Find(x => x.Id == id).SingleOrDefaultAsync();

    private static HttpRequestMessage Write(string method, string path)
    {
        var content = method switch
        {
            "PUT /units"   => JsonContent.Create(new { name = "Child", parent = RootId }),
            "PATCH parent" => JsonContent.Create(new { parentId = RootId, index = 0 }),
            "PATCH order"  => JsonContent.Create(new { index = 0 }),
            "POST order"   => JsonContent.Create(new[] { new { id = RankId, name = "Private" } }),
            _ => JsonContent.Create(
                new
                {
                    id = RankId,
                    name = "Zx",
                    teamspeakGroup = "9"
                }
            )
        };
        var verb = method.Split(' ')[0];
        return new HttpRequestMessage(new HttpMethod(verb), path) { Content = content };
    }

    [Theory]
    [InlineData("POST", "/ranks")]
    [InlineData("PATCH", "/ranks")]
    [InlineData("DELETE", "/ranks/{rank}")]
    [InlineData("POST order", "/ranks/order")]
    [InlineData("PUT", "/roles")]
    [InlineData("PATCH", "/roles")]
    [InlineData("DELETE", "/roles/{role}")]
    [InlineData("PATCH parent", "/units/{grandchild}/parent")]
    [InlineData("PATCH order", "/units/{grandchild}/order")]
    public async Task A_non_admin_cannot_write_ranks_roles_or_units(string method, string route)
    {
        var path = route.Replace("{rank}", RankId).Replace("{role}", RoleId).Replace("{child}", ChildId).Replace("{grandchild}", GrandchildId);

        var response = await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command, Permissions.Personnel)
                                  .SendAsync(Write(method, path));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Units().CountDocumentsAsync(FilterDefinition<DomainUnit>.Empty)).Should().Be(3);
        (await StoredUnit(GrandchildId)).Parent.Should().Be(ChildId);
    }

    [Fact]
    public async Task Moving_a_unit_under_its_own_descendant_is_refused_through_both_routes()
    {
        var admin = _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Admin);

        var put = await admin.PutAsJsonAsync($"/units/{ChildId}", new { name = "Child", parent = GrandchildId });
        var patch = await admin.PatchAsJsonAsync($"/units/{ChildId}/parent", new { parentId = GrandchildId, index = 0 });

        put.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        patch.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StoredUnit(ChildId)).Parent.Should().Be(RootId);
    }

    [Fact]
    public async Task The_root_cannot_change_parent_through_either_route()
    {
        var admin = _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Admin);
        var otherRoot = ObjectId.GenerateNewId().ToString();
        await Units()
        .InsertOneAsync(
            new DomainUnit
            {
                Id = otherRoot,
                Name = "Other root",
                Parent = ObjectId.Empty.ToString()
            }
        );

        var put = await admin.PutAsJsonAsync($"/units/{RootId}", new { name = "Root", parent = otherRoot });
        var patch = await admin.PatchAsJsonAsync($"/units/{RootId}/parent", new { parentId = otherRoot, index = 0 });

        put.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        patch.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StoredUnit(RootId)).Parent.Should().Be(ObjectId.Empty.ToString());
    }

    [Theory]
    [InlineData("root")]
    [InlineData("parent")]
    public async Task Deleting_the_root_or_a_unit_with_children_is_refused(string which)
    {
        var id = which == "root" ? RootId : ChildId;

        var response = await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Admin).DeleteAsync($"/units/{id}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StoredUnit(id)).Should().NotBeNull();
    }

    [Fact]
    public async Task An_admin_can_delete_a_leaf_unit()
    {
        var response = await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Admin).DeleteAsync($"/units/{GrandchildId}");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await StoredUnit(GrandchildId)).Should().BeNull();
    }
}
