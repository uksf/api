using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Models.Response;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("feedback-captures/allowed")]
[Authorize]
public class FeedbackCaptureAllowedController(IFeedbackCaptureService captures) : ControllerBase
{
    [HttpGet]
    public FeedbackAllowedResponse Allowed()
    {
        return new FeedbackAllowedResponse(captures.Allowed());
    }
}
