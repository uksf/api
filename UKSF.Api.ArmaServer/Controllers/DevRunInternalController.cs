using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.ArmaServer.Services;

namespace UKSF.Api.ArmaServer.Controllers;

public record DevRunLogRequest(string Line);

public record DevRunFinishRequest(string Status, string Reason);

[ApiController]
[Route("dev-run/internal")]
public class DevRunInternalController(IDevRunService service) : ControllerBase
{
    [HttpPost("{runId}/log")]
    public async Task<IActionResult> AppendLog(string runId, [FromBody] DevRunLogRequest body)
    {
        await service.AppendLogAsync(runId, body.Line ?? "");
        return NoContent();
    }

    [HttpPost("{runId}/result")]
    public async Task<IActionResult> AppendResult(string runId)
    {
        using var reader = new StreamReader(Request.Body);
        var payload = await reader.ReadToEndAsync();
        await service.AppendResultAsync(runId, payload);
        return NoContent();
    }

    [HttpPost("{runId}/finish")]
    public async Task<IActionResult> Finish(string runId)
    {
        using var reader = new StreamReader(Request.Body);
        var body = await reader.ReadToEndAsync();
        var request = string.IsNullOrWhiteSpace(body) ? null : JsonSerializer.Deserialize<DevRunFinishRequest>(body, FinishJson);
        var failed = string.Equals(request?.Status, "failed", StringComparison.OrdinalIgnoreCase);
        await service.FinishAsync(runId, failed ? request.Reason ?? UnexplainedFailure : null);
        return NoContent();
    }

    private const string UnexplainedFailure = "Extension reported a failed finish without a reason.";
    private static readonly JsonSerializerOptions FinishJson = new() { PropertyNameCaseInsensitive = true };
}
