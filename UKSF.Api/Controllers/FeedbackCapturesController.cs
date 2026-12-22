using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Request;
using UKSF.Api.Models.Response;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("feedback-captures")]
[Authorize]
public class FeedbackCapturesController(IFeedbackCaptureService captures, IHttpContextService http) : ControllerBase
{
    [HttpGet("allowed")]
    public FeedbackAllowedResponse Allowed()
    {
        RequireUser();
        return new FeedbackAllowedResponse(captures.Allowed());
    }

    [HttpPost]
    [RequestSizeLimit(8_000_000)]
    public async Task<FeedbackCreatedResponse> Create([FromBody] CreateFeedbackCaptureRequest request)
    {
        RequireUser();
        return new FeedbackCreatedResponse(await captures.Create(request));
    }

    [HttpGet]
    public IReadOnlyList<FeedbackCaptureSummaryResponse> List()
    {
        RequireUser();
        return captures.List();
    }

    [HttpGet("{id}")]
    public FeedbackCaptureDetailResponse Read(string id)
    {
        RequireUser();
        return captures.Read(id);
    }

    [HttpGet("{id}/screenshot")]
    public IActionResult Screenshot(string id)
    {
        RequireUser();
        var shot = captures.Screenshot(id);
        return File(shot.Bytes, shot.ContentType);
    }

    [HttpPost("{id}/resolve")]
    public async Task<FeedbackCaptureSummaryResponse> Resolve(string id, [FromBody] ResolveFeedbackCaptureRequest request)
    {
        RequireUser();
        return await captures.Resolve(id, request);
    }

    private void RequireUser()
    {
        if (!http.IsUserAuthenticated())
        {
            throw new UnauthorizedException();
        }
    }
}
