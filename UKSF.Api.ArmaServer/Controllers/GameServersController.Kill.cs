using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;

namespace UKSF.Api.ArmaServer.Controllers;

public partial class GameServersController
{
    private static readonly JsonSerializerOptions KillIdentityJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true
    };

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

        await RefuseStaleKill(gameServer);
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

    private async Task RefuseStaleKill(DomainGameServer gameServer)
    {
        if (!RequestHasBody())
        {
            return;
        }

        TrackedProcess confirmed;
        try
        {
            confirmed = await JsonSerializer.DeserializeAsync<TrackedProcess>(Request.Body, KillIdentityJson);
        }
        catch (JsonException)
        {
            throw new BadRequestException("The kill request was not a process identity");
        }

        if (confirmed != gameServer.ServerProcess)
        {
            throw new BadRequestException($"The processes for '{gameServer.Name}' changed. Reload the page and try again");
        }
    }

    private bool RequestHasBody() => Request.ContentLength is > 0 || (Request.Body.CanSeek && Request.Body.Length > 0);
}
