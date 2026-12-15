using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class TrainingCategoryAssignmentTests : IAsyncLifetime
{
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await TrainingsHost.Start();
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Theory]
    [InlineData("omitted")]
    [InlineData("null")]
    [InlineData("stale")]
    [InlineData("deleted")]
    public async Task Legacy_patch_saves_the_edit_and_never_touches_the_category(string variant)
    {
        var medical = await _host.AddCategory("Medical");
        var aviation = await _host.AddCategory("Aviation");
        var deleted = await _host.AddCategory("Old");
        (await _host.Commander().DeleteAsync($"/training-categories/{deleted}")).StatusCode.Should().Be(HttpStatusCode.OK);
        var trainingId = await _host.InsertTraining("CLS", medical);
        var body = new JsonObject
        {
            ["id"] = trainingId,
            ["name"] = "Combat Life Saver",
            ["shortName"] = "CLS",
            ["teamspeakGroup"] = "1"
        };
        if (variant != "omitted")
        {
            body["categoryId"] = variant switch
            {
                "stale"   => aviation,
                "deleted" => deleted,
                _         => null
            };
        }

        var response = await _host.Commander().PatchAsJsonAsync("/trainings", body);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var stored = await _host.StoredTraining(trainingId);
        stored.Name.Should().Be("Combat Life Saver");
        stored.CategoryId.Should().Be(medical);
    }

    [Fact]
    public async Task Legacy_post_creates_an_uncategorised_training()
    {
        var medical = await _host.AddCategory("Medical");

        var response = await _host.Commander()
        .PostAsJsonAsync(
            "/trainings",
            new
            {
                name = "CLS",
                shortName = "CLS",
                teamspeakGroup = "1",
                categoryId = medical
            }
        );

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await _host.Trainings().Find(x => x.Name == "CLS").SingleAsync()).CategoryId.Should().BeNull();
    }

    [Fact]
    public async Task Put_category_sets_then_clears_the_category_and_returns_the_trainings()
    {
        var medical = await _host.AddCategory("Medical");
        var trainingId = await _host.InsertTraining("CLS", null);

        var set = await _host.Commander().PutAsJsonAsync($"/trainings/{trainingId}/category", new { categoryId = medical });

        set.StatusCode.Should().Be(HttpStatusCode.OK);
        (await TrainingsHost.Json(set)).EnumerateArray().Single().GetProperty("categoryId").GetString().Should().Be(medical);
        (await _host.StoredCategoryId(trainingId)).Should().Be(medical);

        var cleared = await _host.Commander().PutAsJsonAsync($"/trainings/{trainingId}/category", new { categoryId = (string)null });

        cleared.StatusCode.Should().Be(HttpStatusCode.OK);
        (await _host.StoredCategoryId(trainingId)).Should().BeNull();
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("not-an-id")]
    public async Task Put_unknown_category_returns_400_and_keeps_the_current_category(string variant)
    {
        var medical = await _host.AddCategory("Medical");
        var trainingId = await _host.InsertTraining("CLS", medical);
        var categoryId = variant == "unknown" ? ObjectId.GenerateNewId().ToString() : variant;

        var response = await _host.Commander().PutAsJsonAsync($"/trainings/{trainingId}/category", new { categoryId });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _host.StoredCategoryId(trainingId)).Should().Be(medical);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"categoryId\":\"\"}")]
    [InlineData("{\"category\":null}")]
    [InlineData("{\"categoryId\":5}")]
    [InlineData("[]")]
    public async Task Put_without_a_category_id_or_explicit_null_returns_400_and_keeps_the_current_category(string body)
    {
        var medical = await _host.AddCategory("Medical");
        var trainingId = await _host.InsertTraining("CLS", medical);

        var response = await _host.Commander().PutAsync($"/trainings/{trainingId}/category", new StringContent(body, Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _host.StoredCategoryId(trainingId)).Should().Be(medical);
    }

    [Fact]
    public async Task Put_with_mixed_case_ids_stores_the_lowercase_category_id()
    {
        var medical = await _host.AddCategory("Medical");
        var trainingId = await _host.InsertTraining("CLS", null);

        var response = await _host.Commander()
                                  .PutAsJsonAsync($"/trainings/{trainingId.ToUpperInvariant()}/category", new { categoryId = medical.ToUpperInvariant() });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await _host.StoredCategoryId(trainingId)).Should().Be(medical);
    }

    [Fact]
    public async Task Put_category_on_unknown_training_returns_404()
    {
        var medical = await _host.AddCategory("Medical");

        var response = await _host.Commander().PutAsJsonAsync($"/trainings/{ObjectId.GenerateNewId()}/category", new { categoryId = medical });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
