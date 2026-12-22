using System.Linq;
using System.Net;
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
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class UnitCommandWritesHttpTests : IAsyncLifetime
{
    private static readonly string RootId = ObjectId.GenerateNewId().ToString();
    private static readonly string ChildId = ObjectId.GenerateNewId().ToString();
    private static readonly string LeafId = ObjectId.GenerateNewId().ToString();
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
                services.AddTransient<IUpdateUnitCommandHandler, UpdateUnitCommandHandler>();
            }
        );
        await Units()
            .InsertManyAsync(
                [
                    Unit(RootId, "Root", ObjectId.Empty.ToString()),
                    Unit(ChildId, "Child", RootId),
                    Unit(LeafId, "Leaf", ChildId)
                ]
            );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private IMongoCollection<DomainUnit> Units() => _host.Database.GetCollection<DomainUnit>("units");

    private static DomainUnit Unit(string id, string name, string parent) =>
        new()
        {
            Id = id,
            Name = name,
            Shortname = name,
            Parent = parent
        };

    private async Task<DomainUnit> Stored(string id) => await Units().Find(x => x.Id == id).SingleOrDefaultAsync();

    private System.Net.Http.HttpClient Command() => _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Command);

    private System.Net.Http.HttpClient Admin() => _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Admin);

    [Fact]
    public async Task Command_without_admin_can_create_edit_and_delete_a_unit()
    {
        var created = await Command()
        .PostAsJsonAsync(
            "/units",
            new
            {
                name = "Signals",
                shortname = "Sig",
                parent = RootId
            }
        );
        var edited = await Command()
        .PutAsJsonAsync(
            $"/units/{ChildId}",
            new
            {
                name = "Child renamed",
                shortname = "Child",
                parent = RootId
            }
        );
        var deleted = await Command().DeleteAsync($"/units/{LeafId}");

        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        edited.StatusCode.Should().Be(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync());
        deleted.StatusCode.Should().Be(HttpStatusCode.OK, await deleted.Content.ReadAsStringAsync());
        (await Units().Find(x => x.Name == "Signals").SingleAsync()).Parent.Should().Be(RootId);
        (await Stored(ChildId)).Name.Should().Be("Child renamed");
        (await Stored(LeafId)).Should().BeNull();
    }

    [Fact]
    public async Task Only_admin_can_reparent_or_reorder()
    {
        var commandParent = await Command().PatchAsJsonAsync($"/units/{LeafId}/parent", new { parentId = RootId, index = 0 });
        var commandOrder = await Command().PatchAsJsonAsync($"/units/{LeafId}/order", new { index = 0 });
        var adminParent = await Admin().PatchAsJsonAsync($"/units/{LeafId}/parent", new { parentId = RootId, index = 0 });

        commandParent.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        commandOrder.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        adminParent.StatusCode.Should().Be(HttpStatusCode.OK, await adminParent.Content.ReadAsStringAsync());
        (await Stored(LeafId)).Parent.Should().Be(RootId);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("edit")]
    [InlineData("move")]
    public async Task A_nonexistent_parent_is_refused_and_writes_nothing(string route)
    {
        var missing = ObjectId.GenerateNewId().ToString();
        var before = await Units().CountDocumentsAsync(FilterDefinition<DomainUnit>.Empty);

        var response = route switch
        {
            "create" => await Admin()
            .PostAsJsonAsync(
                "/units",
                new
                {
                    name = "Orphan",
                    shortname = "Orphan",
                    parent = missing
                }
            ),
            "edit" => await Admin()
            .PutAsJsonAsync(
                $"/units/{ChildId}",
                new
                {
                    name = "Child",
                    shortname = "Child",
                    parent = missing
                }
            ),
            _ => await Admin().PatchAsJsonAsync($"/units/{LeafId}/parent", new { parentId = missing, index = 0 })
        };

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await Units().CountDocumentsAsync(FilterDefinition<DomainUnit>.Empty)).Should().Be(before);
        (await Stored(ChildId)).Parent.Should().Be(RootId);
        (await Stored(LeafId)).Parent.Should().Be(ChildId);
    }

    [Fact]
    public async Task Editing_a_unit_under_its_own_child_is_refused()
    {
        var response = await Admin()
        .PutAsJsonAsync(
            $"/units/{ChildId}",
            new
            {
                name = "Child",
                shortname = "Child",
                parent = LeafId
            }
        );

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await Stored(ChildId)).Parent.Should().Be(RootId);
    }

    [Fact]
    public async Task A_valid_child_stays_reachable_from_the_branch_root()
    {
        var response = await Admin()
        .PostAsJsonAsync(
            "/units",
            new
            {
                name = "Signals",
                shortname = "Sig",
                parent = ChildId
            }
        );

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var created = await Units().Find(x => x.Name == "Signals").SingleAsync();
        var parent = await Stored(created.Parent);
        var root = await Stored(parent.Parent);
        root.Parent.Should().Be(ObjectId.Empty.ToString());
        parent.Id.Should().Be(ChildId);
    }
}
