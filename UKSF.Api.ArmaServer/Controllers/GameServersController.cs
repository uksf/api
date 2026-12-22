using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.ArmaServer.Exceptions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Models.Parameters;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Request;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Controllers;

[Route("[controller]")]
[Permissions(Permissions.Nco, Permissions.Servers, Permissions.Command)]
public partial class GameServersController(
    IGameServersService gameServersService,
    IGameServerProcessManager processManager,
    IMissionsService missionsService,
    IRptLogService rptLogService,
    IUksfLogger logger,
    IHttpContextService httpContextService,
    IGameServerLaunchService gameServerLaunchService,
    IMissionFileAoService missionFileAoService
) : ControllerBase
{
    [HttpGet]
    [Authorize]
    public GameServersUpdate GetGameServers()
    {
        var servers = gameServersService.GetServers();
        var update = GameServerProcessManager.BuildServersUpdate(
            servers,
            GameServerProcessManager.CountInstances(servers),
            rptLogService,
            missionFileAoService,
            missionsService
        );
        update.Servers = update.Servers.Select(WithoutSecretsForNonAdmin).ToList();
        return update;
    }

    [HttpGet("available")]
    [Authorize]
    public bool NameTaken([FromQuery] string name, [FromQuery] string id = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new BadRequestException("No name given");
        }

        GameServerAccess.RejectReservedName(name);
        return gameServersService.CheckServer(name.Trim(), string.IsNullOrEmpty(id) ? null : id) is not null;
    }

    [HttpPost("check/{check}")]
    [Authorize]
    public DomainGameServer CheckGameServers(string check, [FromBody] DomainGameServer gameServer = null)
    {
        GameServerAccess.RejectReservedName(check);
        return WithoutSecretsForNonAdmin(gameServersService.CheckServer(check, gameServer?.Id));
    }

    private DomainGameServer WithoutSecretsForNonAdmin(DomainGameServer server)
    {
        if (server is not null && !httpContextService.UserHasPermission(Permissions.Admin))
        {
            server.Password = null;
            server.AdminPassword = null;
        }

        return server;
    }

    [HttpPut]
    [Permissions(Permissions.Admin)]
    public async Task AddServer([FromBody] DomainGameServer gameServer)
    {
        await gameServersService.AddServerAsync(gameServer);
        await processManager.PushAllServersUpdateAsync();
    }

    [HttpPatch]
    [Permissions(Permissions.Admin)]
    public async Task<bool> EditGameServer([FromBody] DomainGameServer gameServer)
    {
        var environmentChanged = await gameServersService.EditServerAsync(gameServer);
        var updatedServer = gameServersService.GetServer(gameServer.Id) ?? throw new BadRequestException("The server no longer exists. Reload the page");
        await processManager.PushServerUpdateAsync(updatedServer);
        return environmentChanged;
    }

    [HttpDelete("{id}")]
    [Permissions(Permissions.Admin)]
    public async Task DeleteGameServer(string id)
    {
        await gameServersService.DeleteServerAsync(id);
        await processManager.PushAllServersUpdateAsync();
    }

    [HttpPatch("order")]
    [Permissions(Permissions.Admin)]
    public async Task UpdateOrder([FromBody] OrderUpdateRequest orderUpdate)
    {
        await gameServersService.UpdateGameServerOrder(orderUpdate);
        await processManager.PushAllServersUpdateAsync();
    }

    [HttpPost("{id}/launch")]
    [Authorize]
    public async Task<List<ValidationReport>> LaunchServer(string id, [FromBody] LaunchServerRequest launchServerRequest)
    {
        EnsureControlEnabled();
        var reports = await gameServerLaunchService.LaunchAsync(id, launchServerRequest.MissionName, httpContextService.GetUserId());
        var serverName = gameServersService.GetServer(id)?.Name ?? id;
        logger.LogAudit($"Game server launched '{launchServerRequest.MissionName}' on '{serverName}'");
        return reports;
    }

    [HttpPost("{id}/stop")]
    [Authorize]
    public async Task StopServer(string id)
    {
        EnsureControlEnabled();
        var gameServer = gameServersService.GetServer(id) ?? throw new BadRequestException("The server no longer exists. Reload the page");
        if (!gameServer.Status.Launching && !gameServer.Status.Running)
        {
            throw new BadRequestException("Server is not running. This shouldn't happen so please contact an admin");
        }

        if (StopPhaseWatchdog.ShutdownAcknowledged(gameServer.Status))
        {
            throw new BadRequestException("Server is already stopping. A second stop would interrupt the shutdown in progress");
        }

        logger.LogAudit($"Game server stop requested for '{gameServer.Name}'");
        await processManager.StopServerAsync(gameServer);
    }

    [HttpPost("stopall")]
    [Authorize]
    public async Task<int> StopAllServers()
    {
        var stopped = 0;
        foreach (var server in gameServersService.GetServers()
                                                 .Where(server => server.Status != null &&
                                                                  (server.Status.Launching || server.Status.Running) &&
                                                                  server.Status.StopPhase == StopPhase.None
                                                 ))
        {
            try
            {
                if (await processManager.StopGracefullyAsync(server))
                {
                    stopped++;
                    logger.LogAudit($"Game server stopped '{server.Name}'");
                }
            }
            catch (Exception exception)
            {
                logger.LogError($"Failed to stop game server '{server.Name}': {exception.Message}", exception);
            }
        }

        return stopped;
    }

    [HttpPost("{id}/kill")]
    [Permissions(Permissions.Admin)]
    public async Task KillServer(string id, [FromQuery] bool confirmDataLoss = false)
    {
        var gameServer = gameServersService.GetServer(id) ?? throw new BadRequestException("The server no longer exists. Reload the page");
        if (!gameServer.Status.Launching &&
            !gameServer.Status.Running &&
            gameServer.Status.StopPhase == StopPhase.None &&
            gameServer.HeadlessClients.Count == 0)
        {
            throw new BadRequestException("Server is not running. This shouldn't happen so please contact an admin");
        }

        if (gameServer.Status.StopPhase != StopPhase.None &&
            !StopPhaseWatchdog.WaitingForAMissionThatNeverLoaded(gameServer.Status) &&
            DateTime.UtcNow < gameServer.Status.KillAllowedAt)
        {
            throw new BadRequestException("Server is stopping normally. Kill becomes available if the shutdown takes longer than expected");
        }

        if (StopPhaseWatchdog.SaveNotYetStored(gameServer.Status) && !confirmDataLoss)
        {
            throw new BadRequestException("Killing now loses persistence data the API has not stored. Reload the page and confirm the kill");
        }

        logger.LogAudit($"Game server kill requested for '{gameServer.Name}' in stop phase {gameServer.Status.StopPhase}");
        try
        {
            await processManager.KillServerAsync(gameServer, confirmDataLoss);
        }
        catch (BadRequestException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception);
            throw new BadRequestException("Failed to stop server. Contact an admin");
        }
    }

    [HttpGet("killall")]
    [Permissions(Permissions.Admin, Permissions.Superadmin)]
    public List<TrackedProcess> KillAllTargets() => processManager.KillAllTargets();

    [HttpPost("killall")]
    [Permissions(Permissions.Admin, Permissions.Superadmin)]
    public async Task KillAllArmaProcesses([FromBody] List<TrackedProcess> confirmed, [FromQuery] bool confirmDataLoss = false)
    {
        if (confirmed is null)
        {
            throw new BadRequestException("killall is a reserved server name");
        }

        var killed = await processManager.KillAllAsync(confirmed, confirmDataLoss);

        logger.LogAudit($"Killed {killed} Arma instances");
        await processManager.PushAllServersUpdateAsync();
    }

    [HttpGet("{id}/mods")]
    [Authorize]
    public List<GameServerMod> GetAvailableMods(string id)
    {
        return gameServersService.GetAvailableMods(id);
    }

    [HttpPost("{id}/mods")]
    [Permissions(Permissions.Servers, Permissions.Admin)]
    public async Task<List<GameServerMod>> SetGameServerMods(string id, [FromBody] DomainGameServer gameServer)
    {
        await gameServersService.SetServerModsAsync(id, gameServer);
        return gameServersService.GetAvailableMods(id);
    }

    [HttpGet("{id}/mods/reset")]
    [Permissions(Permissions.Servers, Permissions.Admin)]
    public GameServerModsDataset ResetGameServerMods(string id)
    {
        return gameServersService.ResetServerMods(id);
    }

    [HttpGet("disabled")]
    [Authorize]
    public bool GetDisabledState()
    {
        return gameServersService.GetDisabledState();
    }

    [HttpPost("disabled")]
    [Permissions(Permissions.Admin)]
    public async Task SetDisabledState([FromBody] JsonElement body)
    {
        if (!GameServerAccess.ReadDisabledState(body, out var state))
        {
            throw new BadRequestException("disabled is a reserved server name");
        }

        await gameServersService.SetDisabledStateAsync(state);
    }

    [HttpGet("{id}/log/download")]
    [Authorize]
    public IActionResult DownloadLog(string id, [FromQuery] string source)
    {
        var server = gameServersService.GetServer(id);
        if (server is null)
        {
            return NotFound("Server not found");
        }

        var filePath = rptLogService.GetLatestRptFilePath(server, source);
        if (filePath == null)
        {
            return NotFound("No log file found");
        }

        var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return File(stream, "text/plain", Path.GetFileName(filePath));
    }

    private void EnsureControlEnabled()
    {
        ServerControl.RejectIfDisabled(gameServersService.GetDisabledState(), httpContextService.UserHasPermission(Permissions.Admin));
    }
}
