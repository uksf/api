using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.ArmaServer.Telemetry;

namespace UKSF.Api.ArmaServer.Controllers;

[ApiController]
[Route("telemetry")]
[AllowAnonymous]
public sealed class TelemetryController(TelemetryService service) : ControllerBase
{
    [HttpGet("time")]
    public IActionResult Time() => Ok(new { utcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });

    [HttpPost("runs/{runId}/producers")]
    [LocalhostOnly]
    public async Task<IActionResult> IssueToken(string runId, [FromBody] TelemetryProducerRequest request)
    {
        if (request is null || !TelemetryService.ValidIdentity(runId)) return BadRequest();
        return await service.IssueToken(runId, request.ProducerId) is { } token ? Ok(new TelemetryTokenResponse(token, service.UploadUrl)) : Unavailable();
    }

    [HttpPut("runs/{runId}/producers/{producerId:int}/segments/{segNo:int}")]
    [RequestSizeLimit(16 * 1024 * 1024)]
    public Task<IActionResult> PutSegment(string runId, int producerId, int segNo) => Upload(runId, producerId, segNo);

    private async Task<IActionResult> Upload(string runId, int producerId, int segNo)
    {
        if (!TelemetryService.ValidIdentity(runId)) return BadRequest();
        if (!service.Enabled) return Unavailable();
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
            "badHash" or "badFormat"   => BadRequest(),
            "conflict"                 => Conflict(new { error = "identityConflict" }),
            "committed" or "duplicate" => Ok(result.Receipt),
            _                          => Unavailable()
        };
    }

    private IActionResult Unavailable()
    {
        Response.Headers["Retry-After"] = "1";
        return StatusCode(503);
    }
}
