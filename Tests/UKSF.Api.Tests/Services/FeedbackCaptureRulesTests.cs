using System.Linq;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Models.Domain;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using Xunit;
using static UKSF.Api.Tests.Services.FeedbackCaptureFixture;

namespace UKSF.Api.Tests.Services;

public class FeedbackCaptureRulesTests
{
    [Fact]
    public void Accepts_a_png_capture_and_strips_a_token_query()
    {
        var capture = FeedbackCaptureRules.Parse(Request(route: "/home?ok=1&token=secret&code=abc"), "account");

        capture.Route.Should().Be("/home?ok=1");
        capture.ScreenshotContentType.Should().Be("image/png");
        capture.Screenshot[0].Should().Be(0x89);
        capture.Status.Should().Be("queued");
        capture.AccountId.Should().Be("account");
    }

    [Theory]
    [InlineData("body")]
    [InlineData("route")]
    [InlineData("viewport")]
    [InlineData("pins")]
    [InlineData("pins[0]")]
    [InlineData("pins[0].viewportBox")]
    [InlineData("pins[0].pageBox")]
    [InlineData("pins[0].locator")]
    [InlineData("apiErrors[0]")]
    public void Rejects_a_missing_part(string field)
    {
        var act = () => FeedbackCaptureRules.Parse(Without(field), "account");

        act.Should().Throw<BadRequestException>().Which.Message.Should().Be($"{field} is required");
    }

    [Fact]
    public void Rejects_an_empty_pin_list()
    {
        var request = Request();
        request.Pins = [];

        Reject(request, "pins is required");
    }

    [Fact]
    public void Rejects_pins_that_all_lack_a_comment()
    {
        var request = Request();
        request.Pins = [Pin(1), Pin(2)];
        request.Pins[0].Comment = null;
        request.Pins[1].Comment = " ";

        Reject(request, "pins requires a comment");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Element")]
    [InlineData("region")]
    public void Rejects_an_unknown_pin_kind(string kind)
    {
        var request = Request();
        request.Pins[0].Kind = kind;

        Reject(request, "pins[0].kind is invalid");
    }

    [Fact]
    public void Drops_the_locator_of_an_area_pin()
    {
        var request = Request();
        request.Pins[0].Kind = "area";

        var pin = FeedbackCaptureRules.Parse(request, "account").Pins[0];

        pin.Kind.Should().Be("area");
        pin.Locator.Should().BeNull();
    }

    [Theory]
    [InlineData("failed Bearer secret-token", "failed Bearer [redacted]")]
    [InlineData("failed eyJabcdefghij", "failed [redacted]")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.SflKxwRJ", "[redacted]")]
    [InlineData("failed Bearer secret-token eyJabcdefghij", "failed Bearer [redacted] [redacted]")]
    public void Redacts_tokens_from_console_errors_and_api_error_paths(string raw, string stored)
    {
        var request = Request();
        request.ConsoleErrors = [raw];
        request.ApiErrors[0].Path = raw;

        var capture = FeedbackCaptureRules.Parse(request, "account");

        capture.ConsoleErrors.Should().Equal(stored);
        capture.ApiErrors.Select(x => x.Path).Should().Equal(stored);
    }

    [Fact]
    public void Redaction_that_grows_a_full_length_value_is_cut_to_the_limit()
    {
        var raw = new string('x', 289) + " Bearer abc";
        raw.Length.Should().Be(300);
        var request = Request();
        request.ConsoleErrors = [raw];
        request.ApiErrors[0].Path = raw;

        var capture = FeedbackCaptureRules.Parse(request, "account");

        var stored = new string('x', 289) + " Bearer [re";
        capture.ConsoleErrors.Should().Equal(stored);
        capture.ApiErrors.Select(x => x.Path).Should().Equal(stored);
    }

    [Fact]
    public void A_console_error_cut_inside_an_emoji_loses_the_whole_emoji_and_can_be_stored()
    {
        var request = Request();
        request.ConsoleErrors = ["Bearer a " + new string('x', 281) + "\U0001F600"];

        var stored = StoreAndLoad(FeedbackCaptureRules.Parse(request, "account"));

        stored.ConsoleErrors.Should().Equal("Bearer [redacted] " + new string('x', 281));
    }

    [Fact]
    public void An_api_error_path_cut_inside_an_emoji_loses_the_whole_emoji_and_can_be_stored()
    {
        var request = Request();
        request.ApiErrors[0].Path = "Bearer a " + new string('x', 281) + "\U0001F600";

        var stored = StoreAndLoad(FeedbackCaptureRules.Parse(request, "account"));

        stored.ApiErrors.Select(x => x.Path).Should().Equal("Bearer [redacted] " + new string('x', 281));
    }

    [Fact]
    public void Redaction_that_shrinks_an_over_long_value_does_not_make_it_valid()
    {
        var raw = "eyJ" + new string('a', 298);
        var console = Request();
        console.ConsoleErrors = [raw];
        var path = Request();
        path.ApiErrors[0].Path = raw;

        Reject(console, "consoleErrors[0] exceeds 300 characters");
        Reject(path, "apiErrors[0].path exceeds 300 characters");
    }

    [Fact]
    public void Drops_the_query_from_an_api_error_path()
    {
        var request = Request();
        request.ApiErrors[0].Path = "/auth?token=secret";

        FeedbackCaptureRules.Parse(request, "account").ApiErrors[0].Path.Should().Be("/auth");
    }

    private static DomainFeedbackCapture StoreAndLoad(DomainFeedbackCapture capture)
    {
        return BsonSerializer.Deserialize<DomainFeedbackCapture>(capture.ToBson());
    }

    private static void Reject(CreateFeedbackCaptureRequest request, string message)
    {
        var act = () => FeedbackCaptureRules.Parse(request, "account");
        act.Should().Throw<BadRequestException>().Which.Message.Should().Be(message);
    }

    private static CreateFeedbackCaptureRequest Without(string field)
    {
        var request = Request();
        switch (field)
        {
            case "body":                return null;
            case "route":               request.Route = " "; break;
            case "viewport":            request.Viewport = null; break;
            case "pins":                request.Pins = null; break;
            case "pins[0]":             request.Pins[0] = null; break;
            case "pins[0].viewportBox": request.Pins[0].ViewportBox = null; break;
            case "pins[0].pageBox":     request.Pins[0].PageBox = null; break;
            case "pins[0].locator":     request.Pins[0].Locator = null; break;
            case "apiErrors[0]":        request.ApiErrors[0] = null; break;
        }

        return request;
    }
}
