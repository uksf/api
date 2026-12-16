using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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

public sealed class UnitTopologyHttpTests : IAsyncLifetime
{
    private static readonly string CombatRoot = ObjectId.GenerateNewId().ToString();
    private static readonly string AuxiliaryRoot = ObjectId.GenerateNewId().ToString();
    private static readonly string SecondaryRoot = ObjectId.GenerateNewId().ToString();
    private static readonly string CompanyId = ObjectId.GenerateNewId().ToString();
    private static readonly string TroopId = ObjectId.GenerateNewId().ToString();
    private static readonly string SectionId = ObjectId.GenerateNewId().ToString();
    private static readonly string SectionTwoId = ObjectId.GenerateNewId().ToString();
    private static readonly string WingId = ObjectId.GenerateNewId().ToString();
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                services.AddMock<IAssignmentService>();
                services.AddMock<INotificationsService>();
                services.AddMock<IUnitsService>();
                services.AddMock<IMedicAttachmentService>();
                services.AddSingleton<IUnitsContext, UnitsContext>();
                services.AddTransient<IGetUnitTreeQuery, GetUnitTreeQuery>();
                services.AddTransient<IUnitTreeMapper, UnitTreeMapper>();
                services.AddTransient<IUpdateUnitCommandHandler, UpdateUnitCommandHandler>();
            }
        );
        await Units()
            .InsertManyAsync(
                [
                    Unit(CombatRoot, "UKSF", ObjectId.Empty.ToString(), UnitBranch.Combat, 0),
                    Unit(AuxiliaryRoot, "Auxiliary", ObjectId.Empty.ToString(), UnitBranch.Auxiliary, 0),
                    Unit(SecondaryRoot, "Secondary", ObjectId.Empty.ToString(), UnitBranch.Secondary, 0),
                    Unit(CompanyId, "Company", CombatRoot, UnitBranch.Combat, 0),
                    Unit(TroopId, "Troop", CompanyId, UnitBranch.Combat, 0),
                    Unit(SectionId, "Section", TroopId, UnitBranch.Combat, 0),
                    Unit(SectionTwoId, "Section Two", TroopId, UnitBranch.Combat, 1),
                    Unit(WingId, "Wing", AuxiliaryRoot, UnitBranch.Auxiliary, 0)
                ]
            );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Adding_under_a_parent_of_another_branch_writes_nothing()
    {
        var before = await Snapshot();

        var response = await Admin()
        .PostAsJsonAsync(
            "/units",
            new
            {
                name = "Detached",
                shortname = "Det",
                parent = CompanyId,
                branch = UnitBranch.Auxiliary
            }
        );

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await Snapshot()).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task A_branch_only_edit_writes_nothing()
    {
        var before = await Snapshot();

        var response = await Admin().PutAsJsonAsync($"/units/{TroopId}", Body(TroopId, "Troop", CompanyId, UnitBranch.Auxiliary));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await Snapshot()).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task A_parent_and_branch_that_disagree_writes_nothing()
    {
        var before = await Snapshot();

        var response = await Admin().PutAsJsonAsync($"/units/{TroopId}", Body(TroopId, "Troop", AuxiliaryRoot, UnitBranch.Combat));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await Snapshot()).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData("move", -1)]
    [InlineData("move", 2)]
    [InlineData("order", -1)]
    [InlineData("order", 2)]
    public async Task An_out_of_range_index_writes_nothing(string route, int index)
    {
        var before = await Snapshot();
        var response = route == "move"
            ? await Admin().PatchAsJsonAsync($"/units/{SectionTwoId}/parent", new { parentId = CompanyId, index })
            : await Admin().PatchAsJsonAsync($"/units/{SectionTwoId}/order", new { index });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await Snapshot()).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task Moving_a_subtree_across_branches_agrees_in_storage_and_the_tree()
    {
        var response = await Admin().PatchAsJsonAsync($"/units/{TroopId}/parent", new { parentId = AuxiliaryRoot, index = 1 });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var stored = await Snapshot();
        stored.Single(x => x.Id == TroopId).Parent.Should().Be(AuxiliaryRoot);
        stored.Where(x => x.Id == TroopId || x.Id == SectionId || x.Id == SectionTwoId).Should().OnlyContain(x => x.Branch == UnitBranch.Auxiliary);
        stored.Single(x => x.Id == CombatRoot).Branch.Should().Be(UnitBranch.Combat);
        stored.Single(x => x.Id == AuxiliaryRoot).Branch.Should().Be(UnitBranch.Auxiliary);
        stored.Single(x => x.Id == SecondaryRoot).Branch.Should().Be(UnitBranch.Secondary);
        stored.Where(x => x.Parent == ObjectId.Empty.ToString()).Select(x => x.Branch).Should().OnlyHaveUniqueItems();

        var tree = await Tree();
        var auxiliaryRoot = tree.AuxiliaryNodes.Single();
        var combatRoot = tree.CombatNodes.Single();
        Flatten(auxiliaryRoot).Select(x => x.Id).Should().Equal(AuxiliaryRoot, WingId, TroopId, SectionId, SectionTwoId);
        Flatten(combatRoot).Select(x => x.Id).Should().Equal(CombatRoot, CompanyId);
        var auxiliaryChildren = stored.Where(x => x.Parent == AuxiliaryRoot).OrderBy(x => x.Order).Select(x => x.Id);
        auxiliaryRoot.Children.Select(x => x.Id).Should().Equal(auxiliaryChildren);
        auxiliaryRoot.Children.Single(x => x.Id == TroopId).Children.Select(x => x.Id).Should().Equal(SectionId, SectionTwoId);
    }

    [Fact]
    public async Task Putting_a_matching_parent_and_branch_moves_the_subtree_together()
    {
        var response = await Admin().PutAsJsonAsync($"/units/{TroopId}", Body(TroopId, "Troop", AuxiliaryRoot, UnitBranch.Auxiliary));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var stored = await Snapshot();
        stored.Single(x => x.Id == TroopId).Parent.Should().Be(AuxiliaryRoot);
        stored.Where(x => x.Id == TroopId || x.Id == SectionId || x.Id == SectionTwoId).Should().OnlyContain(x => x.Branch == UnitBranch.Auxiliary);
        stored.Single(x => x.Id == CombatRoot).Branch.Should().Be(UnitBranch.Combat);
        stored.Single(x => x.Id == AuxiliaryRoot).Branch.Should().Be(UnitBranch.Auxiliary);
    }

    [Fact]
    public async Task Reordering_to_the_first_slot_matches_the_tree()
    {
        var response = await Admin().PatchAsJsonAsync($"/units/{SectionTwoId}/order", new { index = 0 });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var stored = await Snapshot();
        stored.Single(x => x.Id == SectionTwoId).Order.Should().Be(0);
        stored.Single(x => x.Id == SectionId).Order.Should().Be(1);
        var troop = Flatten((await Tree()).CombatNodes.Single()).Single(x => x.Id == TroopId);
        troop.Children.Select(x => x.Id).Should().Equal(SectionTwoId, SectionId);
    }

    [Fact]
    public async Task A_same_branch_append_matches_the_stored_sibling_order()
    {
        var response = await Admin().PatchAsJsonAsync($"/units/{SectionTwoId}/parent", new { parentId = CompanyId, index = 1 });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var stored = await Snapshot();
        stored.Single(x => x.Id == SectionTwoId).Should().Match<StoredUnit>(x => x.Parent == CompanyId && x.Branch == UnitBranch.Combat && x.Order == 1);
        stored.Single(x => x.Id == TroopId).Branch.Should().Be(UnitBranch.Combat);
        var tree = await Tree();
        tree.CombatNodes.Single()
            .Children.Single()
            .Children.Select(x => x.Id)
            .Should()
            .Equal(stored.Where(x => x.Parent == CompanyId).OrderBy(x => x.Order).Select(x => x.Id));
    }

    [Fact]
    public async Task An_unchanged_cross_branch_child_can_be_renamed_without_rewriting_the_trees()
    {
        await Units().UpdateOneAsync(x => x.Id == WingId, Builders<DomainUnit>.Update.Set(x => x.Parent, CompanyId));
        var before = await Snapshot();

        var response = await Admin().PutAsJsonAsync($"/units/{WingId}", Body(WingId, "Wing renamed", CompanyId, UnitBranch.Auxiliary, "W2"));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var stored = await Snapshot();
        stored.Single(x => x.Id == WingId).Name.Should().Be("Wing renamed");
        stored.Single(x => x.Id == WingId).Parent.Should().Be(CompanyId);
        stored.Single(x => x.Id == WingId).Branch.Should().Be(UnitBranch.Auxiliary);
        stored.Where(x => x.Id != WingId)
              .Select(x => new
                  {
                      x.Id,
                      x.Parent,
                      x.Branch,
                      x.Order
                  }
              )
              .Should()
              .Equal(
                  before.Where(x => x.Id != WingId)
                  .Select(x => new
                      {
                          x.Id,
                          x.Parent,
                          x.Branch,
                          x.Order
                      }
                  )
              );
        stored.Single(x => x.Id == CombatRoot).Branch.Should().Be(UnitBranch.Combat);
        stored.Single(x => x.Id == AuxiliaryRoot).Branch.Should().Be(UnitBranch.Auxiliary);
    }

    private System.Net.Http.HttpClient Admin() => _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Admin);

    private IMongoCollection<DomainUnit> Units() => _host.Database.GetCollection<DomainUnit>("units");

    private static DomainUnit Unit(string id, string name, string parent, UnitBranch branch, int order) =>
        new()
        {
            Id = id,
            Name = name,
            Shortname = name,
            Parent = parent,
            Branch = branch,
            Order = order,
            Members = []
        };

    private static object Body(string id, string name, string parent, UnitBranch branch, string shortname = null) =>
        new
        {
            id,
            name,
            shortname = shortname ?? name,
            parent,
            branch
        };

    private async Task<List<StoredUnit>> Snapshot()
    {
        var stored = await Units().Find(FilterDefinition<DomainUnit>.Empty).ToListAsync();
        return stored.OrderBy(x => x.Id).Select(x => new StoredUnit(x.Id, x.Name, x.Shortname, x.Parent, x.Branch, x.Order)).ToList();
    }

    private async Task<UnitTreeDto> Tree()
    {
        var response = await Admin().GetAsync("/units/tree");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<UnitTreeDto>(Json);
    }

    private static IEnumerable<UnitTreeNodeDto> Flatten(UnitTreeNodeDto node)
    {
        yield return node;
        foreach (var child in node.Children.SelectMany(Flatten))
        {
            yield return child;
        }
    }

    private sealed record StoredUnit(string Id, string Name, string Shortname, string Parent, UnitBranch Branch, int Order);
}
