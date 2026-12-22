using System;
using System.Linq;
using FluentAssertions;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class FeedbackCaptureRulesTests
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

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

    [Fact]
    public void Accepts_a_jpeg_whose_markers_say_it_is_an_image()
    {
        var jpeg = Convert.ToBase64String([0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x00, 0x01, 0x00, 0x01, 0x01, 0x01, 0x11, 0x00, 0xFF, 0xD9]);

        var capture = FeedbackCaptureRules.Parse(Request(contentType: "image/jpeg", screenshot: jpeg), "account");

        capture.ScreenshotContentType.Should().Be("image/jpeg");
    }

    [Fact]
    public void Rejects_a_screenshot_over_the_size_limit()
    {
        var oversized = new string('A', ((FeedbackCaptureLimits.ScreenshotMaxBytes + 2) / 3) * 4 + 1);

        Reject(Request(screenshot: oversized), "screenshot");
    }

    [Fact]
    public void Rejects_a_content_type_that_is_not_an_image()
    {
        Reject(Request(contentType: "image/gif"), "contentType");
    }

    [Fact]
    public void Rejects_bytes_that_are_not_the_declared_image()
    {
        Reject(Request(contentType: "image/jpeg"), "screenshot");
        Reject(Request(screenshot: Convert.ToBase64String([0xFF, 0xD8, 0xFF, 0x00, 0x11, 0x22, 0x33, 0x44])), "screenshot");
    }

    [Fact]
    public void Rejects_a_missing_screenshot()
    {
        Reject(Request(screenshot: ""), "screenshot");
    }

    [Fact]
    public void Rejects_too_many_pins()
    {
        var request = Request();
        request.Pins = Enumerable.Range(1, FeedbackCaptureLimits.PinsMax + 1).Select(n => Pin(n)).ToList();

        Reject(request, "pins");
    }

    [Fact]
    public void Rejects_a_comment_over_the_length_limit()
    {
        var request = Request();
        request.Pins[0].Comment = new string('x', FeedbackCaptureLimits.CommentMax + 1);

        Reject(request, "pins[0].comment");
    }

    [Fact]
    public void Rejects_a_route_over_the_length_limit()
    {
        Reject(Request(route: "/" + new string('a', FeedbackCaptureLimits.RouteMax)), "route");
    }

    [Fact]
    public void Rejects_a_css_path_over_the_length_limit()
    {
        var request = Request();
        request.Pins[0].Locator.CssPath = new string('a', FeedbackCaptureLimits.CssPathMax + 1);

        Reject(request, "pins[0].locator.cssPath");
    }

    [Fact]
    public void Rejects_locator_text_over_the_length_limit()
    {
        var request = Request();
        request.Pins[0].Locator.Text = new string('a', FeedbackCaptureLimits.TextMax + 1);

        Reject(request, "pins[0].locator.text");
    }

    [Fact]
    public void Rejects_an_element_pin_without_a_locator()
    {
        var request = Request();
        request.Pins[0].Locator = null;

        Reject(request, "pins[0].locator");
    }

    [Fact]
    public void Rejects_too_many_console_errors_and_redacts_a_bearer_token()
    {
        var request = Request();
        request.ConsoleErrors = Enumerable.Range(0, FeedbackCaptureLimits.ErrorsMax + 1).Select(i => $"e{i}").ToList();
        Reject(request, "consoleErrors");

        request.ConsoleErrors = ["failed Bearer secret-token eyJabcdefghij"];
        var capture = FeedbackCaptureRules.Parse(request, "account");
        capture.ConsoleErrors[0].Should().NotContain("secret-token");
        capture.ConsoleErrors[0].Should().Contain("Bearer [redacted]");
    }

    [Fact]
    public void Rejects_a_resolution_note_over_the_length_limit()
    {
        var act = () => FeedbackCaptureRules.Note(new string('n', FeedbackCaptureLimits.NoteMax + 1));

        act.Should().Throw<BadRequestException>().WithMessage("*resolutionNote*");
    }

    [Fact]
    public void Drops_an_authorization_query_from_an_api_error_path()
    {
        var request = Request();
        request.ApiErrors =
        [
            new FeedbackApiErrorRequest
            {
                Method = "GET",
                Path = "/auth?token=secret",
                Status = 401,
                At = "2026-01-01T00:00:00Z"
            }
        ];

        var capture = FeedbackCaptureRules.Parse(request, "account");

        capture.ApiErrors[0].Path.Should().Be("/auth");
        capture.ApiErrors[0].Path.Should().NotContain("secret");
    }

    private static void Reject(CreateFeedbackCaptureRequest request, string field)
    {
        var act = () => FeedbackCaptureRules.Parse(request, "account");
        act.Should().Throw<BadRequestException>().WithMessage($"*{field}*");
    }

    private static CreateFeedbackCaptureRequest Request(string route = "/home", string contentType = "image/png", string screenshot = Png)
    {
        return new CreateFeedbackCaptureRequest
        {
            Route = route,
            Viewport = new FeedbackViewportRequest
            {
                Width = 1280,
                Height = 900,
                DevicePixelRatio = 1
            },
            AppVersion = "12",
            Pins = [Pin(1)],
            ContentType = contentType,
            ScreenshotBase64 = screenshot
        };
    }

    private static FeedbackPinRequest Pin(int n)
    {
        return new FeedbackPinRequest
        {
            N = n,
            Kind = "element",
            Comment = "Change this",
            ViewportBox = new FeedbackBoxRequest
            {
                X = 1,
                Y = 2,
                Width = 3,
                Height = 4
            },
            PageBox = new FeedbackBoxRequest
            {
                X = 1,
                Y = 20,
                Width = 3,
                Height = 4
            },
            Locator = new FeedbackLocatorRequest
            {
                Role = "link",
                Name = "Home",
                TestId = "side-nav",
                CssPath = "a",
                Text = "Home"
            }
        };
    }
}
