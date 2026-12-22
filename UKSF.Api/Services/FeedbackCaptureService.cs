using UKSF.Api.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Domain;
using UKSF.Api.Models.Request;
using UKSF.Api.Models.Response;

namespace UKSF.Api.Services;

public interface IFeedbackCaptureService
{
    bool Allowed();
    Task<string> Create(CreateFeedbackCaptureRequest request);
    IReadOnlyList<FeedbackCaptureSummaryResponse> List();
    FeedbackCaptureDetailResponse Read(string id);
    FeedbackScreenshot Screenshot(string id);
    Task<FeedbackCaptureSummaryResponse> Resolve(string id, ResolveFeedbackCaptureRequest request);
}

public class FeedbackCaptureService(IFeedbackCaptureContext captures, IVariablesService variables, IHttpContextService http) : IFeedbackCaptureService
{
    public bool Allowed()
    {
        return FeedbackCaptureAccess.MayCapture(variables, FeedbackCaptureAccess.RealAccountId(http));
    }

    public async Task<string> Create(CreateFeedbackCaptureRequest request)
    {
        var accountId = RequireAccount();
        var capture = FeedbackCaptureRules.Parse(request, accountId);
        await captures.Add(capture);
        return capture.Id;
    }

    public IReadOnlyList<FeedbackCaptureSummaryResponse> List()
    {
        RequireAccount();
        return captures.Get().OrderByDescending(capture => capture.CreatedAt).Select(Summary).ToList();
    }

    public FeedbackCaptureDetailResponse Read(string id)
    {
        RequireAccount();
        return Detail(Find(id));
    }

    public FeedbackScreenshot Screenshot(string id)
    {
        RequireAccount();
        var capture = Find(id);
        return new FeedbackScreenshot(capture.Screenshot, capture.ScreenshotContentType);
    }

    public async Task<FeedbackCaptureSummaryResponse> Resolve(string id, ResolveFeedbackCaptureRequest request)
    {
        RequireAccount();
        var capture = Find(id);
        var note = FeedbackCaptureRules.Note(request?.ResolutionNote);
        await captures.MarkResolved(id, note);
        capture.Status = "resolved";
        capture.ResolutionNote = note;
        return Summary(capture);
    }

    private string RequireAccount()
    {
        var accountId = FeedbackCaptureAccess.RealAccountId(http);
        FeedbackCaptureAccess.Require(variables, accountId);
        return accountId;
    }

    private DomainFeedbackCapture Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new NotFoundException("feedback capture not found");
        }

        return captures.GetSingle(id) ?? throw new NotFoundException("feedback capture not found");
    }

    private static FeedbackCaptureSummaryResponse Summary(DomainFeedbackCapture capture)
    {
        return new FeedbackCaptureSummaryResponse(
            capture.Id,
            capture.CreatedAt,
            capture.Status,
            capture.Route,
            capture.AppVersion,
            capture.Pins?.Count ?? 0,
            capture.ResolutionNote
        );
    }

    private static FeedbackCaptureDetailResponse Detail(DomainFeedbackCapture capture)
    {
        return new FeedbackCaptureDetailResponse(
            capture.Id,
            capture.CreatedAt,
            capture.Status,
            capture.AccountId,
            capture.Route,
            capture.ViewportWidth,
            capture.ViewportHeight,
            capture.DevicePixelRatio,
            capture.AppVersion,
            (capture.Pins ?? []).Select(Pin).ToList(),
            (capture.ApiErrors ?? []).Select(error => new FeedbackApiErrorResponse(error.Method, error.Path, error.Status, error.At)).ToList(),
            capture.ConsoleErrors ?? [],
            capture.ScreenshotContentType,
            capture.Screenshot is null ? null : Convert.ToBase64String(capture.Screenshot),
            capture.ResolutionNote
        );
    }

    private static FeedbackPinResponse Pin(DomainFeedbackPin pin)
    {
        return new FeedbackPinResponse(
            pin.N,
            pin.Kind,
            pin.Comment,
            Box(pin.ViewportBox),
            Box(pin.PageBox),
            pin.Locator is null
                ? null
                : new FeedbackLocatorResponse(pin.Locator.Role, pin.Locator.Name, pin.Locator.TestId, pin.Locator.CssPath, pin.Locator.Text)
        );
    }

    private static FeedbackBoxResponse Box(DomainFeedbackBox box)
    {
        return box is null ? null : new FeedbackBoxResponse(box.X, box.Y, box.Width, box.Height);
    }
}
