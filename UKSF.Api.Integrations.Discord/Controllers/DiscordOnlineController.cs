using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Integrations.Discord.Models;
using UKSF.Api.Integrations.Discord.Services;

namespace UKSF.Api.Integrations.Discord.Controllers;

[Route("discord")]
public class DiscordOnlineController(IDiscordOnlineCountService discordOnlineCountService) : ControllerBase
{
    [HttpGet("online")]
    [AllowAnonymous]
    public DiscordOnlineCount Get()
    {
        return discordOnlineCountService.Get();
    }
}
