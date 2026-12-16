using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using UKSF.Api.Core.Configuration;
using MongoDB.Bson;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("[controller]")]
public class SteamConnectionController : ControllerBase
{
    private readonly string _url;
    private readonly string _urlReturn;
    private readonly AppSettings _settings;
    private readonly ConnectOriginStore _origins;

    public SteamConnectionController(IOptions<AppSettings> options, ConnectOriginStore origins)
    {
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
    public IActionResult Success([FromQuery] string validation, [FromQuery] string steamid, string transaction = null)
    {
        return Redirect($"{ReturnOrigin(transaction)}/profile?{GetUrlParameters(validation, steamid)}");
    }

    [HttpGet("success/application/{transaction?}")]
    public IActionResult SuccessFromApplication([FromQuery] string validation, [FromQuery] string steamid, string transaction = null)
    {
        return Redirect($"{ReturnOrigin(transaction)}/application?{GetUrlParameters(validation, steamid)}");
    }

    private IActionResult Start(string path)
    {
        var transaction = Request.Query.ContainsKey("returnOrigin")
            ? $"/{_origins.Start(HttpContext, _settings, "steam", Request.Query["returnOrigin"].ToString())}"
            : "";
        return Challenge(new AuthenticationProperties { RedirectUri = $"{_url}/steamconnection/{path}{transaction}" }, "Steam");
    }

    private string ReturnOrigin(string transaction) => transaction == null ? _urlReturn : _origins.Take(HttpContext, _settings, "steam", transaction);

    private static string GetUrlParameters(string validation, string steamid)
    {
        if (steamid == null || steamid.Length != 17 || steamid.Any(x => x < '0' || x > '9') || !ObjectId.TryParse(validation, out _))
        {
            return "steamid=fail";
        }

        return $"validation={validation}&steamid={steamid}";
    }
}
