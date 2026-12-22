using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Filters;
using UKSF.Api.Models.Domain;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class FeedbackCapturesHttpTests : IAsyncLifetime
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";
    private const string OlderId = "65a000000000000000000001";
    private const string NewerId = "65a000000000000000000002";
    private readonly string _listed = ObjectId.GenerateNewId().ToString();
    private readonly string _unlisted = ObjectId.GenerateNewId().ToString();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                services.AddMock<IVariablesService>()
                        .Setup(x => x.GetVariable("FEEDBACK_CAPTURE_ACCOUNT_IDS"))
                        .Returns(new DomainVariableItem { Key = "FEEDBACK_CAPTURE_ACCOUNT_IDS", Item = _listed });
                services.AddSingleton<IFeedbackCaptureContext, FeedbackCaptureContext>();
                services.AddTransient<IFeedbackCaptureService, FeedbackCaptureService>();
                services.AddHostedService<FeedbackCaptureIndexes>();
            }
        );
        await Captures.InsertManyAsync([Capture(OlderId, 1, 1), Capture(NewerId, 2, 2)]);
        _host.ClearCommands();
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private MongoDB.Driver.IMongoCollection<DomainFeedbackCapture> Captures => _host.Database.GetCollection<DomainFeedbackCapture>("feedbackCaptures");

    public static TheoryData<string, string> GuardedRoutes =>
        new()
        {
            { "GET", "/feedback-captures" },
            { "POST", "/feedback-captures" },
            { "GET", $"/feedback-captures/{OlderId}" },
            { "GET", $"/feedback-captures/{OlderId}/screenshot" },
            { "POST", $"/feedback-captures/{OlderId}/resolve" }
        };

    [Theory]
    [MemberData(nameof(GuardedRoutes))]
    public async Task Every_route_refuses_an_unlisted_caller_before_reading_the_body(string method, string path)
    {
        (await SendUnreadableBody(_host.As(_unlisted), method, path)).Should().Be(HttpStatusCode.Forbidden);
        (await SendUnreadableBody(_host.AsImpersonated(_listed, _unlisted), method, path)).Should().Be(HttpStatusCode.Forbidden);
        (await SendUnreadableBody(_host.Anonymous(), method, path)).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void Only_the_allowed_route_lacks_the_access_filter()
    {
        var unguarded = _host.Services.GetRequiredService<EndpointDataSource>()
                             .Endpoints.OfType<RouteEndpoint>()
                             .Where(x => x.RoutePattern.RawText!.TrimStart('/').StartsWith("feedback-captures", StringComparison.OrdinalIgnoreCase))
                             .Where(x => !HasAccessFilter(x))
                             .Select(x => x.RoutePattern.RawText);

        unguarded.Should().Equal("feedback-captures/allowed");
    }

    [Fact]
    public async Task Allowed_answers_about_the_real_account_and_needs_a_session()
    {
        (await _host.As(_listed).GetStringAsync("/feedback-captures/allowed")).Should().Be("{\"allowed\":true}");
        (await _host.As(_unlisted).GetStringAsync("/feedback-captures/allowed")).Should().Be("{\"allowed\":false}");
        (await _host.AsImpersonated(_unlisted, _listed).GetStringAsync("/feedback-captures/allowed")).Should().Be("{\"allowed\":true}");
        (await _host.AsImpersonated(_listed, _unlisted).GetStringAsync("/feedback-captures/allowed")).Should().Be("{\"allowed\":false}");
        (await _host.Anonymous().GetAsync("/feedback-captures/allowed")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task List_is_newest_first_and_leaves_sorting_and_image_removal_to_the_database()
    {
        var list = await Json(await _host.As(_listed).GetAsync("/feedback-captures"));

        list.EnumerateArray().Select(x => x.GetProperty("id").GetString()).Should().Equal(NewerId, OlderId);
        list.EnumerateArray().Select(x => x.GetProperty("pinCount").GetInt32()).Should().Equal(2, 1);
        var stages = _host.LastCommand("aggregate", "feedbackCaptures")["pipeline"].AsBsonArray.Select(x => x.ToJson());
        stages.Should().Equal("{ \"$sort\" : { \"createdAt\" : -1 } }", "{ \"$limit\" : 200 }", "{ \"$project\" : { \"screenshot\" : 0 } }");
    }

    [Fact]
    public async Task Startup_indexes_captures_newest_first()
    {
        var indexes = await (await Captures.Indexes.ListAsync()).ToListAsync();

        indexes.Select(x => x["key"].ToJson()).Should().Equal("{ \"_id\" : 1 }", "{ \"createdAt\" : -1 }");
    }

    [Fact]
    public async Task Detail_names_the_image_type_without_the_image()
    {
        var detail = await Json(await _host.As(_listed).GetAsync($"/feedback-captures/{OlderId}"));

        detail.GetProperty("screenshotContentType").GetString().Should().Be("image/png");
        detail.EnumerateObject().Select(x => x.Name).Should().NotContain("screenshotBase64");
    }

    [Fact]
    public async Task Screenshot_returns_the_bytes_with_safe_headers()
    {
        var response = await _host.As(_listed).GetAsync($"/feedback-captures/{OlderId}/screenshot");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsByteArrayAsync()).Should().Equal(Convert.FromBase64String(Png));
        response.Content.Headers.ContentType!.ToString().Should().Be("image/png");
        response.Headers.TryGetValues("X-Content-Type-Options", out var sniffing).Should().BeTrue();
        sniffing.Should().Equal("nosniff");
        response.Headers.TryGetValues("Cache-Control", out var caching).Should().BeTrue();
        caching.Should().Equal("no-store");
    }

    [Theory]
    [InlineData("GET", "/feedback-captures/abc")]
    [InlineData("GET", "/feedback-captures/abc/screenshot")]
    [InlineData("POST", "/feedback-captures/abc/resolve")]
    [InlineData("GET", "/feedback-captures/65a000000000000000000009")]
    public async Task Malformed_and_unknown_ids_are_not_found(string method, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST")
        {
            request.Content = JsonContent.Create(new { });
        }

        (await _host.As(_listed).SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Resolving_again_without_a_note_keeps_the_note_and_the_screenshot()
    {
        var caller = _host.As(_listed);

        await Json(await caller.PostAsJsonAsync($"/feedback-captures/{OlderId}/resolve", new { resolutionNote = "fixed" }));
        var again = await Json(await caller.PostAsJsonAsync($"/feedback-captures/{OlderId}/resolve", new { }));

        again.GetProperty("status").GetString().Should().Be("resolved");
        again.GetProperty("resolutionNote").GetString().Should().Be("fixed");
        var stored = await Captures.Find(x => x.Id == OlderId).SingleAsync();
        stored.Status.Should().Be("resolved");
        stored.ResolutionNote.Should().Be("fixed");
        stored.Screenshot.Should().Equal(Convert.FromBase64String(Png));
        (await Captures.Find(x => x.Id == NewerId).SingleAsync()).Status.Should().Be("queued");
    }

    [Fact]
    public async Task Create_stores_a_queued_capture_for_the_real_account()
    {
        var box = new
        {
            x = 1,
            y = 2,
            width = 3,
            height = 4
        };
        var created = await Json(
            await _host.AsImpersonated(_unlisted, _listed)
                       .PostAsJsonAsync(
                           "/feedback-captures",
                           new
                           {
                               route = "/home",
                               viewport = new
                               {
                                   width = 1280,
                                   height = 900,
                                   devicePixelRatio = 1.5
                               },
                               pins = new[]
                               {
                                   new
                                   {
                                       n = 1,
                                       kind = "area",
                                       comment = "Spacing",
                                       viewportBox = box,
                                       pageBox = box
                                   }
                               },
                               contentType = "image/png",
                               screenshotBase64 = Png
                           }
                       )
        );

        var id = created.GetProperty("id").GetString();
        var stored = await Captures.Find(x => x.Id == id).SingleAsync();
        stored.AccountId.Should().Be(_listed);
        stored.Status.Should().Be("queued");
        stored.Screenshot.Should().Equal(Convert.FromBase64String(Png));
    }

    [Fact]
    public void Create_declares_an_eight_million_byte_body_limit()
    {
        var endpoint = _host.Services.GetRequiredService<EndpointDataSource>()
                            .Endpoints.OfType<RouteEndpoint>()
                            .Single(x => x.RoutePattern.RawText == "feedback-captures" &&
                                         x.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains("POST")
                            );

        endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize.Should().Be(8_000_000);
    }

    private static bool HasAccessFilter(Endpoint endpoint)
    {
        var filters = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()?.FilterDescriptors ?? [];
        return filters.Any(x => x.Filter is TypeFilterAttribute filter && filter.ImplementationType == typeof(FeedbackCaptureAccessFilter));
    }

    private static async Task<HttpStatusCode> SendUnreadableBody(HttpClient client, string method, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST")
        {
            request.Content = new StringContent("{not json", Encoding.UTF8, "application/json");
        }

        return (await client.SendAsync(request)).StatusCode;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonSerializer.Deserialize<JsonElement>(body);
    }

    private static DomainFeedbackCapture Capture(string id, int day, int pins)
    {
        return new DomainFeedbackCapture
        {
            Id = id,
            AccountId = "65a0000000000000000000aa",
            CreatedAt = new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc),
            Status = "queued",
            Route = "/home",
            Pins = Enumerable.Range(1, pins).Select(n => new DomainFeedbackPin { N = n, Kind = "area" }).ToList(),
            ScreenshotContentType = "image/png",
            Screenshot = Convert.FromBase64String(Png)
        };
    }
}
