using Microsoft.AspNetCore.Mvc;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Controllers;

[Route("telemetry/statistics")]
public sealed class TelemetryStatisticsController(TelemetryStatisticsPass pass) : ControllerBase
{
    [HttpGet]
    [Permissions(Permissions.Superadmin)]
    public async Task<IActionResult> Compute([FromQuery] string[] run, CancellationToken cancellationToken = default)
    {
        if (run is not { Length: > 0 } || !run.All(TelemetryService.ValidIdentity)) return BadRequest();
        var result = await pass.Compute(run, cancellationToken);
        return result is null ? StatusCode(503) : Ok(result);
    }
}
