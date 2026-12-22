namespace UKSF.Api.Models.Response;

public record FeedbackAllowedResponse(bool Allowed);

public record FeedbackCreatedResponse(string Id);

public record FeedbackCaptureSummaryResponse(
    string Id,
    DateTime CreatedAt,
    string Status,
    string Route,
    string AppVersion,
    int PinCount,
    string ResolutionNote
);

public record FeedbackCaptureDetailResponse(
    string Id,
    DateTime CreatedAt,
    string Status,
    string AccountId,
    string Route,
    int ViewportWidth,
    int ViewportHeight,
    double DevicePixelRatio,
    string AppVersion,
    IReadOnlyList<FeedbackPinResponse> Pins,
    IReadOnlyList<FeedbackApiErrorResponse> ApiErrors,
    IReadOnlyList<string> ConsoleErrors,
    string ScreenshotContentType,
    string ScreenshotBase64,
    string ResolutionNote
);

public record FeedbackPinResponse(
    int N,
    string Kind,
    string Comment,
    FeedbackBoxResponse ViewportBox,
    FeedbackBoxResponse PageBox,
    FeedbackLocatorResponse Locator
);

public record FeedbackBoxResponse(double X, double Y, double Width, double Height);

public record FeedbackLocatorResponse(string Role, string Name, string TestId, string CssPath, string Text);

public record FeedbackApiErrorResponse(string Method, string Path, int Status, string At);

public record FeedbackScreenshot(byte[] Bytes, string ContentType);
