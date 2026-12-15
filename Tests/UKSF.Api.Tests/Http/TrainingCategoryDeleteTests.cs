using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core.Models.Domain;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class TrainingCategoryDeleteTests : IAsyncLifetime
{
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await TrainingsHost.Start(memoryCache: true);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Delete_by_mixed_case_id_clears_its_trainings_and_removes_the_category()
    {
        var medical = await _host.AddCategory("Medical");
        var aviation = await _host.AddCategory("Aviation");
        var cls = await _host.InsertTraining("CLS", medical);
        var firstAid = await _host.InsertTraining("First Aid", medical);
        var pilot = await _host.InsertTraining("Pilot", aviation);
        (await _host.Member().GetAsync("/trainings")).StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await _host.Commander().DeleteAsync($"/training-categories/{medical.ToUpperInvariant()}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await _host.StoredCategoryId(cls)).Should().BeNull();
        (await _host.StoredCategoryId(firstAid)).Should().BeNull();
        (await _host.StoredCategoryId(pilot)).Should().Be(aviation);
        (await _host.StoredCategoryNames()).Should().Equal("Aviation");
        var listed = (await TrainingsHost.Json(await _host.Member().GetAsync("/trainings"))).EnumerateArray().ToList();
        listed.Single(x => x.GetProperty("id").GetString() == cls).GetProperty("categoryId").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Delete_of_unknown_category_returns_404()
    {
        var response = await _host.Commander().DeleteAsync($"/training-categories/{ObjectId.GenerateNewId()}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Rename_that_matches_no_category_returns_404()
    {
        var response = await _host.Commander().PatchAsJsonAsync($"/training-categories/{ObjectId.GenerateNewId()}", new { name = "Medicine" });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _host.Categories().Find(FilterDefinition<DomainTrainingCategory>.Empty).CountDocumentsAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Rename_to_the_trimmed_lowercase_name_of_another_category_returns_400()
    {
        await _host.AddCategory("Medical");
        var aviation = await _host.AddCategory("Aviation");

        var response = await _host.Commander().PatchAsJsonAsync($"/training-categories/{aviation}", new { name = " MEDICAL " });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _host.StoredCategoryNames()).Should().BeEquivalentTo("Medical", "Aviation");
    }

    [Fact]
    public async Task A_category_can_change_the_casing_of_its_own_name()
    {
        var id = await _host.AddCategory("Medical");

        var response = await _host.Commander().PatchAsJsonAsync($"/training-categories/{id}", new { name = " MEDICAL " });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await _host.StoredCategoryNames()).Should().Equal("MEDICAL");
    }
}
