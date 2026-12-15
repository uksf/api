using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    private static readonly TimeSpan CommandTimeoutUnderServerLock = TimeSpan.FromSeconds(5);
    private const string SqfShutdownCommandEnvelope = "[\"shutdown\"]";

    public async Task StopServerAsync(DomainGameServer requested)
    {
        await WithCurrentServerAsync(requested.Id, StopCurrentServerAsync);
        EnsureMonitorRunning();
    }

    public async Task<bool> StopGracefullyAsync(DomainGameServer requested)
    {
        var started = false;
        var found = await WithCurrentServerAsync(
            requested.Id,
            async server =>
            {
                if (!server.Status.Running || !StopPhaseWatchdog.MissionLoaded(server.Status) || server.Status.StopPhase != StopPhase.None)
                {
                    logger.LogInfo($"Not stopping '{server.Name}': it is not eligible for graceful shutdown");
                    return;
                }

                await BeginGracefulStopAsync(server);
                started = true;
            }
        );
        if (!found) logger.LogInfo($"Not stopping server '{requested.Id}': it no longer exists");
        if (started) EnsureMonitorRunning();
        return started;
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
        await BeginGracefulStopAsync(server);
    }

    private async Task StopCurrentServerAsync(DomainGameServer current)
    {
        if (StopPhaseWatchdog.Rank(current.Status.StopPhase) > 0 && !ShutdownUnacknowledged(current.Status))
        {
            logger.LogWarning($"Ignoring stop for '{current.Name}': it is already stopping in phase {current.Status.StopPhase}");
            return;
        }

        if (current.Status.Running && StopPhaseWatchdog.MissionLoaded(current.Status))
        {
            await BeginGracefulStopAsync(current);
            return;
        }

        await KillServerCoreAsync(current);
        await PushServerUpdateAsync(current);
    }

    private async Task BeginGracefulStopAsync(DomainGameServer current)
    {
        if (current.Status.StopPhase == StopPhase.None)
        {
            current.Status.StopPhase = StopPhase.Ending;
            current.Status.StopRequestedAt = DateTime.UtcNow;
            current.Status.StopPhaseEnteredAt = null;
            current.Status.KillAllowedAt = StopPhaseWatchdog.KillOfferAt(current.Status);
            await gameServersContext.Update(current.Id, GameServerUpdates.StopState(current.Status));
        }

        await SendShutdownCommandAsync(current);
        await PushServerUpdateAsync(current);
    }

    private static bool ShutdownUnacknowledged(GameServerStatus status) => status.StopPhase == StopPhase.Ending && status.StopPhaseEnteredAt is null;

    private async Task SendShutdownCommandAsync(DomainGameServer server)
    {
        _shutdownSentAt[server.Id] = DateTime.UtcNow;
        if (OwnedProcesses.Probe(server.ServerProcess) != OwnedProcessState.Matches)
        {
            logger.LogWarning($"Not sending shutdown for '{server.Name}': the server process this API launched is no longer running");
            return;
        }

        await SendShutdownAsync(server.ApiPort, $"game server '{server.Name}'");
    }

    private async Task SendShutdownAsync(int port, string context)
    {
        try
        {
            using var client = httpClientFactory.CreateClient();
            client.Timeout = CommandTimeoutUnderServerLock;
            var content = new StringContent(SqfShutdownCommandEnvelope, System.Text.Encoding.UTF8, "text/plain");
            await client.PostAsync($"http://127.0.0.1:{port}/command", content);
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
