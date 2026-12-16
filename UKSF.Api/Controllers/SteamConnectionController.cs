using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("[controller]")]
public class SteamConnectionController(IOptions<AppSettings> options, ISteamLinkService links) : ControllerBase
{
    private readonly AppSettings _settings = options.Value;

    [HttpGet]
    public IActionResult Get() => RejectOldStart();

    [HttpGet("application")]
    public IActionResult GetFromApplication() => RejectOldStart();

    [HttpPost("start")]
    [Authorize]
    public async Task<IActionResult> Start([FromBody] SteamConnectionStartRequest request)
    {
        var origin = links.CanonicalOrigin(_settings, request?.ReturnOrigin);
        if (origin is null)
        {
            throw new UksfException("Return origin is not allowed", 400);
        }

        var accountId = User.FindFirstValue(ClaimTypes.Sid);
        var started = await links.Start(accountId, origin, request.Application);
        SteamLinkService.IssueBrowserCookie(Response, started.Token, started.BrowserSecret);
        return Ok(new { url = $"{ApiUrl()}/steamconnection/challenge/{started.Token}" });
    }

    [HttpGet("challenge/{transaction}")]
    public async Task<IActionResult> Challenge(string transaction)
    {
        if (!await links.BoundToBrowser(transaction, SteamLinkService.ReadBrowserSecret(Request, transaction)))
        {
            return BadRequest();
        }

        var link = await links.FindActive(transaction);
        if (link is null)
        {
            return BadRequest();
        }

        var path = link.Application ? "success/application" : "success";
        return Challenge(new AuthenticationProperties { RedirectUri = $"{ApiUrl()}/steamconnection/{path}/{transaction}" }, "Steam");
    }

    [HttpGet("success/{transaction?}")]
    public Task<IActionResult> Success([FromQuery] string validation, [FromQuery] string steamid, string transaction = null)
    {
        return Return(transaction, false, "profile", validation, steamid);
    }

    [HttpGet("success/application/{transaction?}")]
    public Task<IActionResult> SuccessFromApplication([FromQuery] string validation, [FromQuery] string steamid, string transaction = null)
    {
        return Return(transaction, true, "application", validation, steamid);
    }

    private async Task<IActionResult> Return(string transaction, bool application, string page, string validation, string steamid)
    {
        var link = await links.FindActive(transaction);
        var origin = link is not null && link.Application == application ? link.ReturnOrigin : Fallback();
        var matched = link is not null && link.Application == application && link.SteamId == steamid && transaction == validation && WellFormed(steamid);
        var query = matched ? $"validation={validation}&steamid={steamid}" : "steamid=fail";
        return Redirect($"{origin}/{page}?{query}");
    }

    private string Fallback()
    {
        if (!string.IsNullOrWhiteSpace(_settings.WebUrl) && WebOrigin.TryCanonicalise(_settings.WebUrl, out var origin))
        {
            return origin;
        }

        return _settings.RedirectUrl;
    }

    private string ApiUrl() => _settings.RedirectApiUrl?.TrimEnd('/');

    private static IActionResult RejectOldStart() => throw new UksfException("Steam connection must be started while signed in", 400);

    private static bool WellFormed(string steamid) => steamid is { Length: 17 } && steamid.All(static x => x is >= '0' and <= '9');
}
