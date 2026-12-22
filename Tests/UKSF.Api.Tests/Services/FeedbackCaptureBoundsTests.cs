using System;
using System.Linq;
using FluentAssertions;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Models.Domain;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using Xunit;
using static UKSF.Api.Tests.Services.FeedbackCaptureFixture;

namespace UKSF.Api.Tests.Services;

public class FeedbackCaptureBoundsTests
{
    [Theory]
    [InlineData("route", 500)]
    [InlineData("appVersion", 80)]
    [InlineData("pins[0].comment", 2_000)]
    [InlineData("pins[0].locator.role", 80)]
    [InlineData("pins[0].locator.name", 200)]
    [InlineData("pins[0].locator.testId", 120)]
    [InlineData("pins[0].locator.cssPath", 500)]
    [InlineData("pins[0].locator.text", 200)]
    [InlineData("apiErrors[0].method", 16)]
    [InlineData("apiErrors[0].path", 300)]
    [InlineData("apiErrors[0].at", 40)]
    [InlineData("consoleErrors[0]", 300)]
    public void Text_is_kept_at_the_limit_and_rejected_one_character_over(string field, int max)
    {
        var full = new string('a', max);

        StoredText(Parse(request => SetText(request, field, full)), field).Should().Be(full);
        var over = () => Parse(request => SetText(request, field, full + "a"));

        over.Should().Throw<BadRequestException>().Which.Message.Should().Be($"{field} exceeds {max} characters");
    }

    [Fact]
    public void Resolution_note_is_kept_at_the_limit_and_rejected_one_character_over()
    {
        var full = new string('n', 2_000);

        FeedbackCaptureRules.Note(full).Should().Be(full);
        var over = () => FeedbackCaptureRules.Note(full + "n");

        over.Should().Throw<BadRequestException>().Which.Message.Should().Be("resolutionNote exceeds 2000 characters");
    }

    [Theory]
    [InlineData("pins")]
    [InlineData("apiErrors")]
    [InlineData("consoleErrors")]
    public void Lists_hold_twenty_items_and_reject_twenty_one(string field)
    {
        StoredCount(Parse(request => Fill(request, field, 20)), field).Should().Be(20);
        var over = () => Parse(request => Fill(request, field, 21));

        over.Should().Throw<BadRequestException>().Which.Message.Should().Be($"{field} exceeds 20");
    }

    [Theory]
    [InlineData("viewport.width", 1, 10_000)]
    [InlineData("viewport.height", 1, 10_000)]
    [InlineData("viewport.devicePixelRatio", 0.5, 8)]
    [InlineData("pins[0].n", 1, 20)]
    [InlineData("pins[0].viewportBox.x", -10_000_000, 10_000_000)]
    [InlineData("pins[0].viewportBox.y", -10_000_000, 10_000_000)]
    [InlineData("pins[0].viewportBox.width", 0, 10_000_000)]
    [InlineData("pins[0].viewportBox.height", 0, 10_000_000)]
    [InlineData("pins[0].pageBox.x", -10_000_000, 10_000_000)]
    [InlineData("pins[0].pageBox.height", 0, 10_000_000)]
    public void Numbers_are_kept_at_each_end_of_the_range(string field, double min, double max)
    {
        StoredNumber(Parse(request => SetNumber(request, field, min)), field).Should().Be(min);
        StoredNumber(Parse(request => SetNumber(request, field, max)), field).Should().Be(max);
    }

    [Theory]
    [InlineData("viewport.width", 0)]
    [InlineData("viewport.width", 10_001)]
    [InlineData("viewport.width", 1.5)]
    [InlineData("viewport.width", double.NaN)]
    [InlineData("viewport.height", 0)]
    [InlineData("viewport.height", 10_001)]
    [InlineData("viewport.devicePixelRatio", 0.49)]
    [InlineData("viewport.devicePixelRatio", 8.01)]
    [InlineData("viewport.devicePixelRatio", double.NaN)]
    [InlineData("viewport.devicePixelRatio", double.PositiveInfinity)]
    [InlineData("viewport.devicePixelRatio", double.NegativeInfinity)]
    [InlineData("pins[0].n", 0)]
    [InlineData("pins[0].n", 21)]
    [InlineData("pins[0].viewportBox.x", -10_000_001)]
    [InlineData("pins[0].viewportBox.x", 10_000_001)]
    [InlineData("pins[0].viewportBox.y", -10_000_001)]
    [InlineData("pins[0].viewportBox.y", double.NaN)]
    [InlineData("pins[0].viewportBox.y", double.PositiveInfinity)]
    [InlineData("pins[0].viewportBox.y", double.NegativeInfinity)]
    [InlineData("pins[0].viewportBox.width", -1)]
    [InlineData("pins[0].viewportBox.width", 10_000_001)]
    [InlineData("pins[0].viewportBox.width", double.NaN)]
    [InlineData("pins[0].viewportBox.height", -1)]
    [InlineData("pins[0].viewportBox.height", 10_000_001)]
    [InlineData("pins[0].viewportBox.height", double.NaN)]
    [InlineData("pins[0].pageBox.x", 10_000_001)]
    [InlineData("pins[0].pageBox.height", -1)]
    public void Numbers_outside_the_range_are_rejected(string field, double value)
    {
        var act = () => Parse(request => SetNumber(request, field, value));

        act.Should().Throw<BadRequestException>().Which.Message.Should().Be($"{field} is invalid");
    }

    private static DomainFeedbackCapture Parse(Action<CreateFeedbackCaptureRequest> change)
    {
        var request = Request();
        change(request);
        return FeedbackCaptureRules.Parse(request, "account");
    }

    private static void SetText(CreateFeedbackCaptureRequest request, string field, string value)
    {
        switch (field)
        {
            case "route":                   request.Route = value; break;
            case "appVersion":              request.AppVersion = value; break;
            case "pins[0].comment":         request.Pins[0].Comment = value; break;
            case "pins[0].locator.role":    request.Pins[0].Locator.Role = value; break;
            case "pins[0].locator.name":    request.Pins[0].Locator.Name = value; break;
            case "pins[0].locator.testId":  request.Pins[0].Locator.TestId = value; break;
            case "pins[0].locator.cssPath": request.Pins[0].Locator.CssPath = value; break;
            case "pins[0].locator.text":    request.Pins[0].Locator.Text = value; break;
            case "apiErrors[0].method":     request.ApiErrors[0].Method = value; break;
            case "apiErrors[0].path":       request.ApiErrors[0].Path = value; break;
            case "apiErrors[0].at":         request.ApiErrors[0].At = value; break;
            case "consoleErrors[0]":        request.ConsoleErrors[0] = value; break;
            default:                        throw new ArgumentOutOfRangeException(nameof(field), field, null);
        }
    }

    private static string StoredText(DomainFeedbackCapture capture, string field)
    {
        return field switch
        {
            "route"                   => capture.Route,
            "appVersion"              => capture.AppVersion,
            "pins[0].comment"         => capture.Pins[0].Comment,
            "pins[0].locator.role"    => capture.Pins[0].Locator.Role,
            "pins[0].locator.name"    => capture.Pins[0].Locator.Name,
            "pins[0].locator.testId"  => capture.Pins[0].Locator.TestId,
            "pins[0].locator.cssPath" => capture.Pins[0].Locator.CssPath,
            "pins[0].locator.text"    => capture.Pins[0].Locator.Text,
            "apiErrors[0].method"     => capture.ApiErrors[0].Method,
            "apiErrors[0].path"       => capture.ApiErrors[0].Path,
            "apiErrors[0].at"         => capture.ApiErrors[0].At,
            "consoleErrors[0]"        => capture.ConsoleErrors[0],
            _                         => throw new ArgumentOutOfRangeException(nameof(field), field, null)
        };
    }

    private static void Fill(CreateFeedbackCaptureRequest request, string field, int count)
    {
        switch (field)
        {
            case "pins":          request.Pins = Enumerable.Range(0, count).Select(_ => Pin(1)).ToList(); break;
            case "apiErrors":     request.ApiErrors = Enumerable.Range(0, count).Select(_ => ApiError()).ToList(); break;
            case "consoleErrors": request.ConsoleErrors = Enumerable.Repeat("failed", count).ToList(); break;
            default:              throw new ArgumentOutOfRangeException(nameof(field), field, null);
        }
    }

    private static int StoredCount(DomainFeedbackCapture capture, string field)
    {
        return field switch
        {
            "pins"          => capture.Pins.Count,
            "apiErrors"     => capture.ApiErrors.Count,
            "consoleErrors" => capture.ConsoleErrors.Count,
            _               => throw new ArgumentOutOfRangeException(nameof(field), field, null)
        };
    }

    private static void SetNumber(CreateFeedbackCaptureRequest request, string field, double value)
    {
        switch (field)
        {
            case "viewport.width":             request.Viewport.Width = value; break;
            case "viewport.height":            request.Viewport.Height = value; break;
            case "viewport.devicePixelRatio":  request.Viewport.DevicePixelRatio = value; break;
            case "pins[0].n":                  request.Pins[0].N = (int)value; break;
            case "pins[0].viewportBox.x":      request.Pins[0].ViewportBox.X = value; break;
            case "pins[0].viewportBox.y":      request.Pins[0].ViewportBox.Y = value; break;
            case "pins[0].viewportBox.width":  request.Pins[0].ViewportBox.Width = value; break;
            case "pins[0].viewportBox.height": request.Pins[0].ViewportBox.Height = value; break;
            case "pins[0].pageBox.x":          request.Pins[0].PageBox.X = value; break;
            case "pins[0].pageBox.height":     request.Pins[0].PageBox.Height = value; break;
            default:                           throw new ArgumentOutOfRangeException(nameof(field), field, null);
        }
    }

    private static double StoredNumber(DomainFeedbackCapture capture, string field)
    {
        return field switch
        {
            "viewport.width"             => capture.ViewportWidth,
            "viewport.height"            => capture.ViewportHeight,
            "viewport.devicePixelRatio"  => capture.DevicePixelRatio,
            "pins[0].n"                  => capture.Pins[0].N,
            "pins[0].viewportBox.x"      => capture.Pins[0].ViewportBox.X,
            "pins[0].viewportBox.y"      => capture.Pins[0].ViewportBox.Y,
            "pins[0].viewportBox.width"  => capture.Pins[0].ViewportBox.Width,
            "pins[0].viewportBox.height" => capture.Pins[0].ViewportBox.Height,
            "pins[0].pageBox.x"          => capture.Pins[0].PageBox.X,
            "pins[0].pageBox.height"     => capture.Pins[0].PageBox.Height,
            _                            => throw new ArgumentOutOfRangeException(nameof(field), field, null)
        };
    }
}
