using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    private static readonly TimeSpan CommandTimeoutUnderServerLock = TimeSpan.FromSeconds(5);
    private const string SqfShutdownCommandEnvelope = "[\"shutdown\"]";
    private const string SqfIdleShutdownCommandEnvelope = "[\"shutdown\",\"idle\"]";

    public async Task StopServerAsync(DomainGameServer requested)
    {
        await WithCurrentServerAsync(requested.Id, StopCurrentServerAsync);
        EnsureMonitorRunning();
    }

    public async Task StopIfIdleAsync(string id)
    {
        var found = await WithCurrentServerAsync(id, StopIfIdleCurrentAsync);
        if (!found)
        {
            logger.LogInfo($"Not stopping server '{id}': it no longer exists");
        }
    }

    private async Task StopIfIdleCurrentAsync(DomainGameServer server)
    {
        if (!server.Status.Running)
        {
            logger.LogInfo($"Not stopping '{server.Name}': it is not running");
            return;
        }

        if (!StopPhaseWatchdog.MissionLoaded(server.Status))
        {
            logger.LogInfo($"Not stopping '{server.Name}': no mission is loaded");
            return;
        }

        if (server.Status.StopPhase != StopPhase.None)
        {
            logger.LogInfo($"Not stopping '{server.Name}': it is already stopping in phase {server.Status.StopPhase}");
            return;
        }

        var roster = await ReadIdleRosterAsync(server);
        if (roster.Reason is not null)
        {
            logger.LogInfo($"Not stopping '{server.Name}': {roster.Reason}");
            return;
        }

        if (roster.Players.Count > 0)
        {
            logger.LogInfo($"Not stopping '{server.Name}': players are {string.Join(", ", roster.Players)}");
            return;
        }

        logger.LogInfo($"Requested shutdown for idle server '{server.Name}'");
        await BeginGracefulStopAsync(server, SqfIdleShutdownCommandEnvelope);
    }

    private async Task StopCurrentServerAsync(DomainGameServer current)
    {
        if (StopPhaseWatchdog.Rank(current.Status.StopPhase) > 0 && !ShutdownUnacknowledged(current.Status))
        {
            logger.LogWarning($"Ignoring stop for '{current.Name}': it is already stopping in phase {current.Status.StopPhase}");
            return;
        }

        if (current.Status.Mission is "" && !StopPhaseWatchdog.MissionLoaded(current.Status))
        {
            await KillServerCoreAsync(current);
            await PushServerUpdateAsync(current);
            return;
        }

        await BeginGracefulStopAsync(current, SqfShutdownCommandEnvelope);
    }

    private async Task BeginGracefulStopAsync(DomainGameServer current, string command)
    {
        if (current.Status.StopPhase == StopPhase.None)
        {
            current.Status.StopPhase = StopPhase.Ending;
            current.Status.StopRequestedAt = DateTime.UtcNow;
            current.Status.StopPhaseEnteredAt = null;
            current.Status.KillAllowedAt = StopPhaseWatchdog.KillOfferAt(current.Status);
            await gameServersContext.Update(current.Id, GameServerUpdates.StopState(current.Status));
        }

        await SendShutdownCommandAsync(current, command);
        await PushServerUpdateAsync(current);
    }

    private static bool ShutdownUnacknowledged(GameServerStatus status) => status.StopPhase == StopPhase.Ending && status.StopPhaseEnteredAt is null;

    private async Task SendShutdownCommandAsync(DomainGameServer server, string command = null)
    {
        command ??= _shutdownCommand.GetValueOrDefault(server.Id, SqfShutdownCommandEnvelope);
        _shutdownCommand[server.Id] = command;
        _shutdownSentAt[server.Id] = DateTime.UtcNow;
        if (OwnedProcesses.Probe(server.ServerProcess) != OwnedProcessState.Matches)
        {
            logger.LogWarning($"Not sending shutdown for '{server.Name}': the server process this API launched is no longer running");
            return;
        }

        await SendShutdownAsync(server.ApiPort, server.Name, command);
    }

    private async Task SendShutdownAsync(int port, string serverName, string command)
    {
        var context = $"game server '{serverName}'";
        try
        {
            using var client = httpClientFactory.CreateClient();
            client.Timeout = CommandTimeoutUnderServerLock;
            using var content = new StringContent(command, System.Text.Encoding.UTF8, "text/plain");
            using var response = await client.PostAsync($"http://127.0.0.1:{port}/command", content);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning($"'{serverName}' refused {command} with status {(int)response.StatusCode}");
            }
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning($"HTTP request failed while stopping {context}: {ex.Message}");
        }
        catch (TaskCanceledException ex)
        {
            logger.LogWarning($"Request timed out while stopping {context}: {ex.Message}");
        }
        catch (Exception exception)
        {
            logger.LogError($"Unexpected error stopping {context}", exception);
        }
    }
}
