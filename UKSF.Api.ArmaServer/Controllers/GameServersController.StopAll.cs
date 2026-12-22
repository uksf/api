using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Exceptions;

namespace UKSF.Api.ArmaServer.Controllers;

public partial class GameServersController
{
    [HttpPost("stopall")]
    [Authorize]
    public async Task<GameServerStopAllResult> StopAllServers()
    {
        if (await RequestHasBody())
        {
            throw new BadRequestException("stopall is a reserved server name");
        }

        EnsureControlEnabled();
        var stopped = new List<GameServerStopAllStopped>();
        var notStopped = new List<GameServerStopAllRefused>();
        foreach (var server in gameServersService.GetServers() ?? [])
        {
            var decision = Decide(server);
            if (!decision.Act)
            {
                continue;
            }

            if (decision.Reason is not null)
            {
                Refuse(notStopped, server, decision.Reason);
                continue;
            }

            try
            {
                var blocked = await processManager.TryStopServerAsync(server);
                if (blocked is null)
                {
                    stopped.Add(new GameServerStopAllStopped(server.Id, server.Name ?? server.Id));
                    logger.LogAudit($"Game server stop requested for '{server.Name}'");
                }
                else
                {
                    Refuse(notStopped, server, blocked);
                }
            }
            catch (Exception exception)
            {
                logger.LogError($"Failed to stop game server '{server.Name}': {exception.Message}", exception);
                notStopped.Add(new GameServerStopAllRefused(server.Id, server.Name ?? server.Id, exception.Message));
            }
        }

        return new GameServerStopAllResult(stopped, notStopped);
    }

    private async Task<bool> RequestHasBody()
    {
        if (Request.ContentLength is > 0)
        {
            return true;
        }

        if (Request.Body is null || !Request.Body.CanRead)
        {
            return false;
        }

        Request.EnableBuffering();
        var buffer = new byte[1];
        var read = await Request.Body.ReadAsync(buffer);
        Request.Body.Position = 0;
        return read > 0;
    }

    private void Refuse(List<GameServerStopAllRefused> notStopped, DomainGameServer server, string reason)
    {
        notStopped.Add(new GameServerStopAllRefused(server.Id, server.Name ?? server.Id, reason));
        logger.LogInfo($"Not stopping '{server.Name}': {reason}");
    }

    private static StopAllDecision Decide(DomainGameServer server)
    {
        if (server.Status is null)
        {
            return new StopAllDecision(true, "unreadable status");
        }

        if (StopPhaseWatchdog.ShutdownAcknowledged(server.Status))
        {
            return new StopAllDecision(true, "Server is already stopping. A second stop would interrupt the shutdown in progress");
        }

        if (server.Status.Launching && !server.Status.Running)
        {
            return new StopAllDecision(true, "launch in progress");
        }

        if (!server.Status.Running)
        {
            return new StopAllDecision(false, null);
        }

        if (!StopPhaseWatchdog.MissionLoaded(server.Status))
        {
            return new StopAllDecision(true, "no mission is loaded");
        }

        return new StopAllDecision(true, null);
    }

    private readonly record struct StopAllDecision(bool Act, string Reason);
}
