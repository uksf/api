using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("[controller]")]
public class SteamConnectionController : ControllerBase
{
    private readonly IConfirmationCodeService _confirmationCodeService;
    private readonly string _url;
    private readonly string _urlReturn;
    private readonly AppSettings _settings;
    private readonly ConnectOriginStore _origins;

    public SteamConnectionController(IConfirmationCodeService confirmationCodeService, IOptions<AppSettings> options, ConnectOriginStore origins)
    {
        _confirmationCodeService = confirmationCodeService;

        var appSettings = options.Value;
        _settings = appSettings;
        _origins = origins;
        _url = appSettings.RedirectApiUrl;
        _urlReturn = appSettings.RedirectUrl;
    }

    [HttpGet]
    public IActionResult Get()
    {
        return Start("success");
    }

    [HttpGet("application")]
    public IActionResult GetFromApplication()
    {
        return Start("success/application");
    }

    [HttpGet("success/{transaction?}")]
    public async Task<IActionResult> Success([FromQuery] string id, string transaction = null)
    {
        return Redirect($"{ReturnOrigin(transaction)}/profile?{await GetUrlParameters(id)}");
    }

    [HttpGet("success/application/{transaction?}")]
    public async Task<IActionResult> SuccessFromApplication([FromQuery] string id, string transaction = null)
    {
        return Redirect($"{ReturnOrigin(transaction)}/application?{await GetUrlParameters(id)}");
    }

    private IActionResult Start(string path)
    {
        var transaction = Request.Query.ContainsKey("returnOrigin")
            ? $"/{_origins.Start(HttpContext, _settings, "steam", Request.Query["returnOrigin"].ToString())}"
            : "";
        return Challenge(new AuthenticationProperties { RedirectUri = $"{_url}/steamconnection/{path}{transaction}" }, "Steam");
    }

    private string ReturnOrigin(string transaction) => transaction == null ? _urlReturn : _origins.Take(HttpContext, _settings, "steam", transaction);

    private async Task<string> GetUrlParameters(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return "steamid=fail";
        }

        var code = await _confirmationCodeService.CreateConfirmationCode(id);
        return $"validation={code}&steamid={id}";
    }
}
