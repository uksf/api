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
            using var buffer = new MemoryStream();
            await Request.Body.CopyToAsync(buffer);
            var rawBody = Encoding.Latin1.GetString(buffer.ToArray());
            await fundingService.Receive(rawBody);
        }
        catch (Exception exception)
        {
            logger.LogError("Funding IPN failed", exception);
        }

        return Ok();
    }

    [HttpGet]
    [Authorize]
    [Permissions(Permissions.Member)]
    public FundingMonthResponse GetMonth()
    {
        return fundingService.CurrentMonth();
    }
}
