using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Exceptions;

namespace UKSF.Api.ArmaServer.Controllers;

public partial class GameServersController
{
    [HttpPost("stopall")]
    [Authorize]
    public async Task<GameServerStopAllResult> StopAllServers([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? body)
    {
        if (body is not { } confirmation || !GameServerAccess.ConfirmsStopAll(confirmation))
        {
            throw new BadRequestException("stopall is a reserved server name");
        }

        EnsureControlEnabled();
        logger.LogAudit("Stop requested for all game servers with a mission loaded");
        var stopped = new List<GameServerStopAllStopped>();
        var notStopped = new List<GameServerStopAllRefused>();
        foreach (var server in gameServersService.GetServers() ?? [])
        {
            var name = server.Name ?? server.Id;
            var outcome = await StopForStopAllAsync(server.Id, name);
            switch (outcome.Result)
            {
                case GameServerStopResult.Sent:
                    stopped.Add(new GameServerStopAllStopped(server.Id, name));
                    LogStopAll(name, () => logger.LogAudit($"Game server stop requested for '{name}'"));
                    break;
                case GameServerStopResult.NotSent:
                    notStopped.Add(new GameServerStopAllRefused(server.Id, name, outcome.Reason));
                    LogStopAll(name, () => logger.LogInfo($"Stop all did not stop '{name}': {outcome.Reason}"));
                    break;
            }
        }

        return new GameServerStopAllResult(stopped, notStopped);
    }

    private async Task<GameServerStopOutcome> StopForStopAllAsync(string id, string name)
    {
        try
        {
            return await processManager.StopIfMissionLoadedAsync(id);
        }
        catch (Exception exception)
        {
            LogStopAll(name, () => logger.LogError($"Failed to stop game server '{name}': {exception.Message}", exception));
            return GameServerStopOutcome.NotSent("The stop failed unexpectedly. Check the server before you try again.");
        }
    }

    private static void LogStopAll(string name, Action write)
    {
        try
        {
            write();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Could not log the stop all result for '{name}': {exception.Message}");
        }
    }
}
