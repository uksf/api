using Microsoft.AspNetCore.Mvc;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Controllers;

[Route("gameservers/lifecycle")]
[Permissions(Permissions.Admin)]
public class GameServerLifecycleController(IGameServerLifecycleReader reader) : ControllerBase
{
    [HttpGet]
    public Task<List<GameServerLifecycle>> Get() => reader.ReadAsync();
}
