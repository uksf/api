using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Core;
using UKSF.Api.Models.Response;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("funding")]
public class FundingController(IFundingService fundingService, IUksfLogger logger) : ControllerBase
{
    [HttpPost("ipn")]
    [AllowAnonymous]
    public async Task<IActionResult> ReceiveIpn()
    {
        try
        {
            var rawBody = await ReadBody();
            if (rawBody is null)
            {
                logger.LogWarning("Funding IPN rejected: body too large");
                return Ok();
            }

            var outcome = await fundingService.Receive(rawBody);
            return outcome == FundingIpnOutcome.Transient ? StatusCode(StatusCodes.Status500InternalServerError) : Ok();
        }
        catch (Exception exception)
        {
            logger.LogError("Funding IPN failed", exception);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    [HttpGet]
    [Authorize]
    [Permissions(Permissions.Member)]
    public FundingMonthResponse GetMonth()
    {
        return fundingService.CurrentMonth();
    }

    private async Task<string> ReadBody()
    {
        var buffer = new byte[FundingService.MaxBodyBytes + 1];
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await Request.Body.ReadAsync(buffer.AsMemory(read));
            if (count == 0)
            {
                break;
            }

            read += count;
        }

        if (read > FundingService.MaxBodyBytes)
        {
            return null;
        }

        return Encoding.Latin1.GetString(buffer, 0, read);
    }
}
