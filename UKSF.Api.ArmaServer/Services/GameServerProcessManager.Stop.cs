using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    private static readonly TimeSpan CommandTimeoutUnderServerLock = TimeSpan.FromSeconds(5);
    private const string SqfShutdownCommandEnvelope = "[\"shutdown\"]";
    private const string SqfIdleShutdownCommandEnvelope = "[\"shutdown\",\"idle\"]";

    public async Task StopServerAsync(DomainGameServer requested)
    {
        await WithRequestedProcessesAsync(requested, StopCurrentServerAsync);
        EnsureMonitorRunning();
    }

    public async Task<string> TryStopServerAsync(DomainGameServer requested)
    {
        var serverLock = GetServerLock(requested.Id);
        if (!await serverLock.WaitAsync(0))
        {
            return "server lock is held";
        }

        try
        {
            var current = gameServersContext.GetSingle(requested.Id);
            if (current is null)
            {
                return "The server no longer exists. Reload the page";
            }

            if (ChangedProcesses(requested, current) is { } changed)
            {
                return changed;
            }

            await StopCurrentServerAsync(current);
            EnsureMonitorRunning();
            return null;
        }
        finally
        {
            serverLock.Release();
        }
    }

    private static string ChangedProcesses(DomainGameServer requested, DomainGameServer current)
    {
        if (requested.ProcessId != current.ProcessId ||
            requested.ServerProcess != current.ServerProcess ||
            !requested.HeadlessClients.ToHashSet().SetEquals(current.HeadlessClients))
        {
            return $"The processes for '{current.Name}' changed. Reload the page and try again";
        }

        return null;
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
        await SendShutdownCommandAsync(server, SqfIdleShutdownCommandEnvelope);
    }

    private async Task StopCurrentServerAsync(DomainGameServer current)
    {
        if (StopPhaseWatchdog.ShutdownAcknowledged(current.Status))
        {
            logger.LogWarning($"Ignoring stop for '{current.Name}': it is already stopping in phase {current.Status.StopPhase}");
            return;
        }

        if (current.Status.Mission is "" && !StopPhaseWatchdog.MissionLoaded(current.Status) && current.ProcessId is not null && current.ServerProcess is null)
        {
            await ReleaseIfExitedAsync(current);
            await PushServerUpdateAsync(current);
            return;
        }

        if (current.Status.StopPhase == StopPhase.None)
        {
            current.Status.StopPhase = StopPhase.Ending;
            current.Status.StopRequestedAt = DateTime.UtcNow;
            current.Status.StopPhaseEnteredAt = null;
            current.Status.KillAllowedAt = StopPhaseWatchdog.KillOfferAt(current.Status);
            await gameServersContext.Update(current.Id, GameServerUpdates.StopState(current.Status));
        }

        await SendOperatorStopAsync(current);
        await PushServerUpdateAsync(current);
    }

    private Task SendOperatorStopAsync(DomainGameServer server)
    {
        _shutdownRequests[server.Id] = (server.ServerProcess, DateTime.UtcNow);
        return SendShutdownCommandAsync(server, SqfShutdownCommandEnvelope);
    }

    private async Task SendShutdownCommandAsync(DomainGameServer server, string command)
    {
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
