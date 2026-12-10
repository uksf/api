using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.ArmaServer.Collector;

namespace UKSF.Api.ArmaServer.Controllers;

[ApiController]
[Route("collector")]
[AllowAnonymous]
public sealed class CollectorController(CollectorService service) : ControllerBase
{
    [HttpGet("time")]
    public IActionResult Time() => Ok(new { utcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });

    [HttpPost("runs/{runId}/producers")]
    [LocalhostOnly]
    public async Task<IActionResult> IssueToken(string runId, [FromBody] CollectorProducerRequest request)
    {
        if (request is null || !CollectorService.ValidIdentity(runId, request.ProducerId)) return BadRequest();
        return Ok(new CollectorTokenResponse(await service.IssueToken(runId, request.ProducerId)));
    }

    [HttpPut("runs/{runId}/producers/{producerId:int}/segments/{segNo:int}")]
    [RequestSizeLimit(16 * 1024 * 1024)]
    public Task<IActionResult> PutSegment(string runId, int producerId, int segNo) => Upload(runId, producerId, segNo);

    [HttpPut("runs/{runId}/producers/{producerId:int}/manifest")]
    [RequestSizeLimit(16 * 1024 * 1024)]
    public Task<IActionResult> PutManifest(string runId, int producerId) => Upload(runId, producerId, null);

    private async Task<IActionResult> Upload(string runId, int producerId, int? segNo)
    {
        if (!CollectorService.ValidIdentity(runId, producerId, segNo)) return BadRequest();
        var remote = HttpContext.Connection.RemoteIpAddress;
        var local = !Request.Headers.ContainsKey("X-Forwarded-For") && remote is not null && IPAddress.IsLoopback(remote);
        if (!local)
        {
            var authorization = Request.Headers.Authorization.ToString();
            if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || !await service.ValidToken(authorization[7..], runId, producerId))
                return Unauthorized();
        }

        var result = await service.Store(runId, producerId, segNo, Request.Headers["X-Uksf-Sha256"].ToString(), Request.Body, HttpContext.RequestAborted);
        return result.Status switch
        {
            "badHash"  => BadRequest(),
            "conflict" => Conflict(new { error = "identityConflict" }),
            _          => Ok(result.Receipt)
        };
    }
}
