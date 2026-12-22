using UKSF.Api.Models.Request;

namespace UKSF.Api.Tests.Services;

public static class FeedbackCaptureFixture
{
    public const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    public static CreateFeedbackCaptureRequest Request(string route = "/home", string contentType = "image/png", string screenshot = Png)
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
            ApiErrors = [ApiError()],
            ConsoleErrors = ["failed"],
            ContentType = contentType,
            ScreenshotBase64 = screenshot
        };
    }

    public static FeedbackPinRequest Pin(int n)
    {
        return new FeedbackPinRequest
        {
            N = n,
            Kind = "element",
            Comment = "Change this",
            ViewportBox = Box(),
            PageBox = Box(),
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

    public static FeedbackApiErrorRequest ApiError()
    {
        return new FeedbackApiErrorRequest
        {
            Method = "GET",
            Path = "/auth",
            Status = 401,
            At = "2026-01-01T00:00:00Z"
        };
    }

    private static FeedbackBoxRequest Box()
    {
        return new FeedbackBoxRequest
        {
            X = 1,
            Y = 2,
            Width = 3,
            Height = 4
        };
    }
}
