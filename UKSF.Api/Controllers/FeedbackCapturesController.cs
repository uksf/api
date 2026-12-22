using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Filters;
using UKSF.Api.Models.Request;
using UKSF.Api.Models.Response;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("feedback-captures")]
[TypeFilter<FeedbackCaptureAccessFilter>]
public class FeedbackCapturesController(IFeedbackCaptureService captures) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(8_000_000)]
    public async Task<FeedbackCreatedResponse> Create([FromBody] CreateFeedbackCaptureRequest request)
    {
        return new FeedbackCreatedResponse(await captures.Create(request));
    }

    [HttpGet]
    public IReadOnlyList<FeedbackCaptureSummaryResponse> List()
    {
        return captures.List();
    }

    [HttpGet("{id}")]
    public FeedbackCaptureDetailResponse Read(string id)
    {
        return captures.Read(id);
    }

    [HttpGet("{id}/screenshot")]
    public IActionResult Screenshot(string id)
    {
        var shot = captures.Screenshot(id);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "no-store";
        return File(shot.Bytes, shot.ContentType);
    }

    [HttpPost("{id}/resolve")]
    public async Task<FeedbackCaptureSummaryResponse> Resolve(string id, [FromBody] ResolveFeedbackCaptureRequest request)
    {
        return await captures.Resolve(id, request);
    }
}
