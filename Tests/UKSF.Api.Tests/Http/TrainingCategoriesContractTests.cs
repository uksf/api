using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class TrainingCategoriesContractTests : IAsyncLifetime
{
    private static readonly string AnyId = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public static IEnumerable<object[]> CommandRoutes =>
    [
        ["POST", "/training-categories"],
        ["PATCH", $"/training-categories/{AnyId}"],
        ["DELETE", $"/training-categories/{AnyId}"],
        ["PUT", $"/trainings/{AnyId}/category"]
    ];

    public static IEnumerable<object[]> AllRoutes => CommandRoutes.Append(["GET", "/training-categories"]);

    public async Task InitializeAsync()
    {
        _host = await TrainingsHost.Start();
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Theory]
    [MemberData(nameof(AllRoutes))]
    public async Task Anonymous_requests_are_unauthorised(string method, string path)
    {
        var response = await _host.Anonymous().SendAsync(Request(method, path));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [MemberData(nameof(CommandRoutes))]
    public async Task Members_without_command_are_forbidden(string method, string path)
    {
        var response = await _host.Member().SendAsync(Request(method, path));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Member_reads_categories_as_id_and_name_sorted_by_name()
    {
        await _host.AddCategory("Medical");
        var aviation = await _host.AddCategory("Aviation");

        var response = await _host.Member().GetAsync("/training-categories");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var categories = (await TrainingsHost.Json(response)).EnumerateArray().ToList();
        categories.Select(x => TrainingsHost.PropertyNames(x).ToList()).Should().AllBeEquivalentTo(new[] { "id", "name" });
        categories.Select(x => x.GetProperty("name").GetString()).Should().Equal("Aviation", "Medical");
        categories[0].GetProperty("id").GetString().Should().Be(aviation);
    }

    [Fact]
    public async Task Command_writes_return_the_category_list_and_validate_names()
    {
        var commander = _host.Commander();

        var created = await commander.PostAsJsonAsync("/training-categories", new { name = " Medical " });
        var id = (await TrainingsHost.Json(created)).EnumerateArray().Single().GetProperty("id").GetString();
        var blank = await commander.PostAsJsonAsync("/training-categories", new { name = "  " });
        var duplicate = await commander.PostAsJsonAsync("/training-categories", new { name = "MEDICAL" });
        var renamed = await commander.PatchAsJsonAsync($"/training-categories/{id}", new { name = "Medicine" });
        var deleted = await commander.DeleteAsync($"/training-categories/{id}");

        created.StatusCode.Should().Be(HttpStatusCode.OK);
        blank.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        duplicate.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        renamed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await TrainingsHost.Json(renamed)).EnumerateArray().Single().GetProperty("name").GetString().Should().Be("Medicine");
        deleted.StatusCode.Should().Be(HttpStatusCode.OK);
        (await TrainingsHost.Json(deleted)).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Legacy_training_list_keeps_its_fields_and_adds_category_id()
    {
        var medical = await _host.AddCategory("Medical");
        await _host.InsertTraining("CLS", medical);

        var response = await _host.Member().GetAsync("/trainings");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var training = (await TrainingsHost.Json(response)).EnumerateArray().Single();
        TrainingsHost.PropertyNames(training).Should().BeEquivalentTo("id", "name", "shortName", "teamspeakGroup", "categoryId");
        training.GetProperty("name").GetString().Should().Be("CLS");
        training.GetProperty("shortName").GetString().Should().Be("CLS");
        training.GetProperty("teamspeakGroup").GetString().Should().Be("1");
        training.GetProperty("categoryId").GetString().Should().Be(medical);
    }

    [Fact]
    public async Task Legacy_training_edit_returns_the_training_list()
    {
        var trainingId = await _host.InsertTraining("CLS", null);

        var response = await _host.Commander()
        .PatchAsJsonAsync(
            "/trainings",
            new
            {
                id = trainingId,
                name = "CLS 2",
                shortName = "CLS",
                teamspeakGroup = "1"
            }
        );

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await TrainingsHost.Json(response)).EnumerateArray().Single().GetProperty("name").GetString().Should().Be("CLS 2");
    }

    private static HttpRequestMessage Request(string method, string path) =>
        new(new HttpMethod(method), path) { Content = method == "GET" || method == "DELETE" ? null : JsonContent.Create(new { name = "x" }) };
}
