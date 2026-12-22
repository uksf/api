using System.Text.RegularExpressions;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Models.Domain;
using UKSF.Api.Models.Request;

namespace UKSF.Api.Services;

public static class FeedbackCaptureRules
{
    private static readonly Regex SecretQuery = new(
        "^(code|token|access_token|refresh_token|id_token|reset|password|authorization|secret)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static readonly Regex Bearer = new(@"Bearer\s+\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Jwt = new(@"eyJ[A-Za-z0-9_-]{10,}", RegexOptions.CultureInvariant);

    public static DomainFeedbackCapture Parse(CreateFeedbackCaptureRequest request, string accountId)
    {
        if (request is null)
        {
            throw new BadRequestException("body is required");
        }

        var bytes = FeedbackCaptureImage.Read(request.ContentType, request.ScreenshotBase64);
        return new DomainFeedbackCapture
        {
            AccountId = accountId,
            CreatedAt = DateTime.UtcNow,
            Status = "queued",
            Route = Route(request.Route),
            ViewportWidth = Viewport(request.Viewport, "width"),
            ViewportHeight = Viewport(request.Viewport, "height"),
            DevicePixelRatio = Ratio(request.Viewport),
            AppVersion = Bound(request.AppVersion ?? "", FeedbackCaptureLimits.VersionMax, "appVersion"),
            Pins = Pins(request.Pins),
            ApiErrors = ApiErrors(request.ApiErrors),
            ConsoleErrors = Console(request.ConsoleErrors),
            ScreenshotContentType = request.ContentType,
            Screenshot = bytes
        };
    }

    public static string Note(string note)
    {
        if (note is null)
        {
            return null;
        }

        return Bound(note, FeedbackCaptureLimits.NoteMax, "resolutionNote");
    }

    private static string Route(string route)
    {
        if (string.IsNullOrWhiteSpace(route))
        {
            throw new BadRequestException("route is required");
        }

        var value = route.Trim();
        var query = value.IndexOf('?');
        if (query >= 0)
        {
            var path = value[..query];
            var kept = value[(query + 1)..]
                       .Split('&', StringSplitOptions.RemoveEmptyEntries)
                       .Where(pair =>
                           {
                               var name = pair.Split('=', 2)[0];
                               return !SecretQuery.IsMatch(Uri.UnescapeDataString(name));
                           }
                       );
            var rest = string.Join('&', kept);
            value = rest.Length == 0 ? path : $"{path}?{rest}";
        }

        return Bound(value, FeedbackCaptureLimits.RouteMax, "route");
    }

    private static int Viewport(FeedbackViewportRequest viewport, string field)
    {
        if (viewport is null)
        {
            throw new BadRequestException("viewport is required");
        }

        var value = field == "width" ? viewport.Width : viewport.Height;
        if (value is < 1 or > 10000 || value != Math.Truncate(value))
        {
            throw new BadRequestException($"viewport.{field} is invalid");
        }

        return (int)value;
    }

    private static double Ratio(FeedbackViewportRequest viewport)
    {
        if (viewport is null)
        {
            throw new BadRequestException("viewport is required");
        }

        if (viewport.DevicePixelRatio is < 0.5 or > 8 || double.IsNaN(viewport.DevicePixelRatio) || double.IsInfinity(viewport.DevicePixelRatio))
        {
            throw new BadRequestException("viewport.devicePixelRatio is invalid");
        }

        return viewport.DevicePixelRatio;
    }

    private static List<DomainFeedbackPin> Pins(List<FeedbackPinRequest> pins)
    {
        if (pins is null || pins.Count == 0)
        {
            throw new BadRequestException("pins is required");
        }

        if (pins.Count > FeedbackCaptureLimits.PinsMax)
        {
            throw new BadRequestException($"pins exceeds {FeedbackCaptureLimits.PinsMax}");
        }

        var parsed = pins.Select((pin, index) => Pin(pin, index)).ToList();
        if (parsed.All(pin => string.IsNullOrWhiteSpace(pin.Comment)))
        {
            throw new BadRequestException("pins requires a comment");
        }

        return parsed;
    }

    private static DomainFeedbackPin Pin(FeedbackPinRequest pin, int index)
    {
        var field = $"pins[{index}]";
        if (pin is null)
        {
            throw new BadRequestException($"{field} is required");
        }

        if (pin.Kind is not ("element" or "area"))
        {
            throw new BadRequestException($"{field}.kind is invalid");
        }

        if (pin.N < 1 || pin.N > FeedbackCaptureLimits.PinsMax)
        {
            throw new BadRequestException($"{field}.n is invalid");
        }

        return new DomainFeedbackPin
        {
            N = pin.N,
            Kind = pin.Kind,
            Comment = Bound(pin.Comment ?? "", FeedbackCaptureLimits.CommentMax, $"{field}.comment"),
            ViewportBox = Box(pin.ViewportBox, $"{field}.viewportBox"),
            PageBox = Box(pin.PageBox, $"{field}.pageBox"),
            Locator = pin.Kind == "element" ? Locator(pin.Locator, $"{field}.locator") : null
        };
    }

    private static DomainFeedbackBox Box(FeedbackBoxRequest box, string field)
    {
        if (box is null)
        {
            throw new BadRequestException($"{field} is required");
        }

        RequireBox(box.X, $"{field}.x");
        RequireBox(box.Y, $"{field}.y");
        if (box.Width < 0 || box.Width > FeedbackCaptureLimits.BoxLimit || double.IsNaN(box.Width))
        {
            throw new BadRequestException($"{field}.width is invalid");
        }

        if (box.Height < 0 || box.Height > FeedbackCaptureLimits.BoxLimit || double.IsNaN(box.Height))
        {
            throw new BadRequestException($"{field}.height is invalid");
        }

        return new DomainFeedbackBox
        {
            X = box.X,
            Y = box.Y,
            Width = box.Width,
            Height = box.Height
        };
    }

    private static void RequireBox(double value, string field)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) > FeedbackCaptureLimits.BoxLimit)
        {
            throw new BadRequestException($"{field} is invalid");
        }
    }

    private static DomainFeedbackLocator Locator(FeedbackLocatorRequest locator, string field)
    {
        if (locator is null || string.IsNullOrWhiteSpace(locator.CssPath))
        {
            throw new BadRequestException($"{field} is required");
        }

        return new DomainFeedbackLocator
        {
            Role = Optional(locator.Role, FeedbackCaptureLimits.RoleMax, $"{field}.role"),
            Name = Optional(locator.Name, FeedbackCaptureLimits.NameMax, $"{field}.name"),
            TestId = Optional(locator.TestId, FeedbackCaptureLimits.TestIdMax, $"{field}.testId"),
            CssPath = Bound(locator.CssPath, FeedbackCaptureLimits.CssPathMax, $"{field}.cssPath"),
            Text = Bound(locator.Text ?? "", FeedbackCaptureLimits.TextMax, $"{field}.text")
        };
    }

    private static List<DomainFeedbackApiError> ApiErrors(List<FeedbackApiErrorRequest> errors)
    {
        if (errors is null)
        {
            return [];
        }

        if (errors.Count > FeedbackCaptureLimits.ErrorsMax)
        {
            throw new BadRequestException($"apiErrors exceeds {FeedbackCaptureLimits.ErrorsMax}");
        }

        return errors.Select((error, index) =>
                         {
                             if (error is null)
                             {
                                 throw new BadRequestException($"apiErrors[{index}] is required");
                             }

                             return new DomainFeedbackApiError
                             {
                                 Method = Bound(error.Method ?? "", FeedbackCaptureLimits.MethodMax, $"apiErrors[{index}].method"),
                                 Path = PathOnly(error.Path, $"apiErrors[{index}].path"),
                                 Status = error.Status,
                                 At = Bound(error.At ?? "", 40, $"apiErrors[{index}].at")
                             };
                         }
                     )
                     .ToList();
    }

    private static string PathOnly(string path, string field)
    {
        var value = path ?? "";
        var query = value.IndexOf('?');
        if (query >= 0)
        {
            value = value[..query];
        }

        return Bound(Redact(value), FeedbackCaptureLimits.ErrorMax, field);
    }

    private static List<string> Console(List<string> errors)
    {
        if (errors is null)
        {
            return [];
        }

        if (errors.Count > FeedbackCaptureLimits.ErrorsMax)
        {
            throw new BadRequestException($"consoleErrors exceeds {FeedbackCaptureLimits.ErrorsMax}");
        }

        return errors.Select((error, index) => Bound(Redact(error ?? ""), FeedbackCaptureLimits.ErrorMax, $"consoleErrors[{index}]")).ToList();
    }

    private static string Redact(string value)
    {
        return Jwt.Replace(Bearer.Replace(value, "Bearer [redacted]"), "[redacted]");
    }

    private static string Optional(string value, int max, string field)
    {
        return string.IsNullOrEmpty(value) ? null : Bound(value, max, field);
    }

    private static string Bound(string value, int max, string field)
    {
        if (value.Length > max)
        {
            throw new BadRequestException($"{field} exceeds {max} characters");
        }

        return value;
    }
}
