using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class RankOrderHttpTests : IAsyncLifetime
{
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                services.AddMock<IAssignmentService>();
                services.AddMock<INotificationsService>();
            }
        );
        await Ranks()
            .InsertManyAsync(
                [
                    Rank("Private", 0),
                    Rank("Lance Corporal", 1),
                    Rank("Corporal", 2)
                ]
            );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private IMongoCollection<DomainRank> Ranks() => _host.Database.GetCollection<DomainRank>("ranks");

    private static DomainRank Rank(string name, int order) =>
        new()
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = name,
            Abbreviation = name[..1],
            TeamspeakGroup = order.ToString(),
            Order = order
        };

    private async Task<DomainRank[]> Stored() => (await Ranks().Find(FilterDefinition<DomainRank>.Empty).ToListAsync()).OrderBy(x => x.Order).ToArray();

    [Fact]
    public async Task Deleting_a_middle_rank_then_adding_keeps_unique_orders_and_sorts_the_new_rank_last()
    {
        var stored = await Stored();
        var admin = _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Admin);

        var deleted = await admin.DeleteAsync($"/ranks/{stored[1].Id}");
        var added = await admin.PostAsJsonAsync(
            "/ranks",
            new
            {
                name = "Sergeant",
                abbreviation = "Sgt",
                teamspeakGroup = "9"
            }
        );

        deleted.StatusCode.Should().Be(HttpStatusCode.OK, await deleted.Content.ReadAsStringAsync());
        added.StatusCode.Should().Be(HttpStatusCode.OK, await added.Content.ReadAsStringAsync());
        var orders = await Stored();
        orders.Select(x => x.Order).Should().OnlyHaveUniqueItems();
        orders.Should().HaveCount(3);
        orders.Last().Name.Should().Be("Sergeant");
        orders.Last().Order.Should().Be(orders.Max(x => x.Order));
    }

    [Fact]
    public async Task Concurrent_adds_get_distinct_orders()
    {
        var admin = _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Admin);

        var first = admin.PostAsJsonAsync(
            "/ranks",
            new
            {
                name = "Sergeant",
                abbreviation = "Sgt",
                teamspeakGroup = "9"
            }
        );
        var second = admin.PostAsJsonAsync(
            "/ranks",
            new
            {
                name = "Staff Sergeant",
                abbreviation = "SSgt",
                teamspeakGroup = "10"
            }
        );
        var responses = await Task.WhenAll(first, second);

        responses.Should().OnlyContain(x => x.StatusCode == HttpStatusCode.OK);
        var orders = await Stored();
        orders.Select(x => x.Order).Should().OnlyHaveUniqueItems();
        orders.Where(x => x.Name is "Sergeant" or "Staff Sergeant").Select(x => x.Order).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Reorder_assigns_the_posted_sequence()
    {
        var stored = await Stored();
        var reversed = stored.Reverse().Select(x => new { id = x.Id, name = x.Name }).ToArray();

        var response = await _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Admin).PostAsJsonAsync("/ranks/order", reversed);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var orders = await Stored();
        orders.Select(x => x.Name).Should().Equal("Corporal", "Lance Corporal", "Private");
        orders.Select(x => x.Order).Should().Equal(0, 1, 2);
    }
}
