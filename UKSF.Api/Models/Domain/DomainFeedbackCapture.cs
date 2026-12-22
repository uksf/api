using UKSF.Api.Core.Models;

namespace UKSF.Api.Models.Domain;

public static class FeedbackCaptureStatus
{
    public const string Queued = "queued";
    public const string Resolved = "resolved";
}

public class DomainFeedbackCapture : MongoObject
{
    public string AccountId { get; set; }
    public DateTime CreatedAt { get; set; }
    public string Status { get; set; }
    public string Route { get; set; }
    public int ViewportWidth { get; set; }
    public int ViewportHeight { get; set; }
    public double DevicePixelRatio { get; set; }
    public string AppVersion { get; set; }
    public List<DomainFeedbackPin> Pins { get; set; } = [];
    public List<DomainFeedbackApiError> ApiErrors { get; set; } = [];
    public List<string> ConsoleErrors { get; set; } = [];
    public string ScreenshotContentType { get; set; }
    public byte[] Screenshot { get; set; }
    public string ResolutionNote { get; set; }
}

public class DomainFeedbackPin
{
    public int N { get; set; }
    public string Kind { get; set; }
    public string Comment { get; set; }
    public DomainFeedbackBox ViewportBox { get; set; }
    public DomainFeedbackBox PageBox { get; set; }
    public DomainFeedbackLocator Locator { get; set; }
}

public class DomainFeedbackBox
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
}

public class DomainFeedbackLocator
{
    public string Role { get; set; }
    public string Name { get; set; }
    public string TestId { get; set; }
    public string CssPath { get; set; }
    public string Text { get; set; }
}

public class DomainFeedbackApiError
{
    public string Method { get; set; }
    public string Path { get; set; }
    public int Status { get; set; }
    public string At { get; set; }
}
