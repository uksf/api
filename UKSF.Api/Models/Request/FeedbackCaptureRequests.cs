namespace UKSF.Api.Models.Request;

public class CreateFeedbackCaptureRequest
{
    public string Route { get; set; }
    public FeedbackViewportRequest Viewport { get; set; }
    public string AppVersion { get; set; }
    public List<FeedbackPinRequest> Pins { get; set; }
    public List<FeedbackApiErrorRequest> ApiErrors { get; set; }
    public List<string> ConsoleErrors { get; set; }
    public string ContentType { get; set; }
    public string ScreenshotBase64 { get; set; }
}

public class FeedbackViewportRequest
{
    public double Width { get; set; }
    public double Height { get; set; }
    public double DevicePixelRatio { get; set; }
}

public class FeedbackPinRequest
{
    public int N { get; set; }
    public string Kind { get; set; }
    public string Comment { get; set; }
    public FeedbackBoxRequest ViewportBox { get; set; }
    public FeedbackBoxRequest PageBox { get; set; }
    public FeedbackLocatorRequest Locator { get; set; }
}

public class FeedbackBoxRequest
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
}

public class FeedbackLocatorRequest
{
    public string Role { get; set; }
    public string Name { get; set; }
    public string TestId { get; set; }
    public string CssPath { get; set; }
    public string Text { get; set; }
}

public class FeedbackApiErrorRequest
{
    public string Method { get; set; }
    public string Path { get; set; }
    public int Status { get; set; }
    public string At { get; set; }
}

public class ResolveFeedbackCaptureRequest
{
    public string ResolutionNote { get; set; }
}
