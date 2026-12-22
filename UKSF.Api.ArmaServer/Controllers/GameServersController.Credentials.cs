using Microsoft.AspNetCore.Mvc;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Controllers;

public partial class GameServersController
{
    [HttpGet("{id}")]
    [Permissions(Permissions.Admin)]
    public DomainGameServer GetGameServer(string id)
    {
        return gameServersService.GetServer(id);
    }
}
