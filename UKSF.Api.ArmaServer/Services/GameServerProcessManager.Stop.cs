using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    private static readonly TimeSpan CommandTimeoutUnderServerLock = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StopAllLockWait = CommandTimeoutUnderServerLock + TimeSpan.FromSeconds(1);
    private const string SqfShutdownCommandEnvelope = "[\"shutdown\"]";
    private const string SqfIdleShutdownCommandEnvelope = "[\"shutdown\",\"idle\"]";
    private const string RetryNote = "The API will try again if the server does not start stopping.";
    private static readonly GameServerStopOutcome AlreadyStopping = GameServerStopOutcome.NotSent("The server is already stopping.");

    private static readonly GameServerStopOutcome Unidentified =
        GameServerStopOutcome.NotSent("The server process could not be identified, so no shutdown was sent.");

    public async Task StopServerAsync(DomainGameServer requested)
    {
        await WithRequestedProcessesAsync(requested, StopCurrentServerAsync);
        EnsureMonitorRunning();
    }

    public async Task<GameServerStopOutcome> StopIfMissionLoadedAsync(string id)
    {
        var serverLock = GetServerLock(id);
        if (!await serverLock.WaitAsync(StopAllLockWait))
        {
            return GameServerStopOutcome.NotSent("Another operation on this server did not finish in time, so no shutdown was sent.");
        }

        try
        {
            var server = gameServersContext.GetSingle(id);
            if (RefusalToStop(server) is { } refusal)
            {
                return refusal;
            }

            var outcome = await StopCurrentServerAsync(server);
            EnsureMonitorRunning();
            return outcome;
        }
        finally
        {
            serverLock.Release();
        }
    }

    private static GameServerStopOutcome RefusalToStop(DomainGameServer server) =>
        server switch
        {
            null                                                                       => GameServerStopOutcome.NotSent("The server no longer exists."),
            { Status: null }                                                           => GameServerStopOutcome.NotSent("The server status could not be read."),
            { Status: var status } when StopPhaseWatchdog.ShutdownAcknowledged(status) => AlreadyStopping,
            { Status: { Launching: true, Running: false } }                            => GameServerStopOutcome.NotSent("The server is still launching."),
            { Status.Running: false }                                                  => GameServerStopOutcome.NotRunning,
            { Status: var status } when !StopPhaseWatchdog.MissionLoaded(status)       => GameServerStopOutcome.NotSent("No mission is loaded on this server."),
            _                                                                          => null
        };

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

    private async Task<GameServerStopOutcome> StopCurrentServerAsync(DomainGameServer current)
    {
        if (StopPhaseWatchdog.ShutdownAcknowledged(current.Status))
        {
            logger.LogWarning($"Ignoring stop for '{current.Name}': it is already stopping in phase {current.Status.StopPhase}");
            return AlreadyStopping;
        }

        if (current.Status.Mission is "" && !StopPhaseWatchdog.MissionLoaded(current.Status) && current.ProcessId is not null && current.ServerProcess is null)
        {
            await ReleaseIfExitedAsync(current);
            await PushServerUpdateAsync(current);
            return Unidentified;
        }

        if (current.Status.StopPhase == StopPhase.None)
        {
            current.Status.StopPhase = StopPhase.Ending;
            current.Status.StopRequestedAt = DateTime.UtcNow;
            current.Status.StopPhaseEnteredAt = null;
            current.Status.KillAllowedAt = StopPhaseWatchdog.KillOfferAt(current.Status);
            await gameServersContext.Update(current.Id, GameServerUpdates.StopState(current.Status));
        }

        var outcome = await SendOperatorStopAsync(current);
        await PushServerUpdateAsync(current);
        return outcome;
    }

    private Task<GameServerStopOutcome> SendOperatorStopAsync(DomainGameServer server)
    {
        _shutdownRequests[server.Id] = (server.ServerProcess, DateTime.UtcNow);
        return SendShutdownCommandAsync(server, SqfShutdownCommandEnvelope);
    }

    private async Task<GameServerStopOutcome> SendShutdownCommandAsync(DomainGameServer server, string command)
    {
        var ownership = OwnedProcesses.Probe(server.ServerProcess);
        if (ownership != OwnedProcessState.Matches)
        {
            logger.LogWarning($"Not sending shutdown for '{server.Name}': the server process this API launched is no longer running");
            return ownership == OwnedProcessState.Gone
                ? GameServerStopOutcome.NotSent("The server process that the API launched is no longer running.")
                : Unidentified;
        }

        return await SendShutdownAsync(server.ApiPort, server.Name, command);
    }

    private async Task<GameServerStopOutcome> SendShutdownAsync(int port, string serverName, string command)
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
                return GameServerStopOutcome.NotSent($"The server refused the shutdown command with status {(int)response.StatusCode}. {RetryNote}");
            }

            return GameServerStopOutcome.Sent;
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning($"HTTP request failed while stopping {context}: {ex.Message}");
            return GameServerStopOutcome.NotSent($"The shutdown command could not reach the server. {RetryNote}");
        }
        catch (TaskCanceledException ex)
        {
            logger.LogWarning($"Request timed out while stopping {context}: {ex.Message}");
            return GameServerStopOutcome.NotSent($"The server did not answer the shutdown command in time. {RetryNote}");
        }
        catch (Exception exception)
        {
            logger.LogError($"Unexpected error stopping {context}", exception);
            return GameServerStopOutcome.NotSent($"The shutdown command failed. {RetryNote}");
        }
    }
}
