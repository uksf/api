using Microsoft.AspNetCore.Mvc;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Controllers;

[Route("missions/ao")]
[Permissions(Permissions.Member)]
public class MissionFileAoController(IMissionFileAoService missionFileAoService) : ControllerBase
{
    [HttpGet("{fileName}")]
    public MissionFileAoResponse Get(string fileName) => new(fileName, missionFileAoService.ForFile(fileName));
}
