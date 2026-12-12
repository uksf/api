using MongoDB.Driver;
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

    private async Task StopCurrentServerAsync(DomainGameServer server)
    {
        var current = gameServersContext.GetSingle(server.Id);
        if (current is null)
        {
            return;
        }

        if (StopPhaseWatchdog.Rank(current.Status.StopPhase) > 0 && !ShutdownUnacknowledged(current.Status))
        {
            logger.LogWarning($"Ignoring stop for '{current.Name}': it is already stopping in phase {current.Status.StopPhase}");
            return;
        }

        if (!current.Status.Running || !StopPhaseWatchdog.MissionLoaded(current.Status))
        {
            await KillServerCoreAsync(current);
            await PushServerUpdateAsync(current);
            return;
        }

        if (current.Status.StopPhase == StopPhase.None)
        {
            current.Status.StopPhase = StopPhase.Ending;
            current.Status.StopRequestedAt = DateTime.UtcNow;
            current.Status.StopPhaseEnteredAt = null;
            current.Status.KillAllowedAt = StopPhaseWatchdog.KillOfferAt(current.Status);
            await gameServersContext.Update(
                current.Id,
                Builders<DomainGameServer>.Update.Set(x => x.Status.StopPhase, current.Status.StopPhase)
                                          .Set(x => x.Status.StopRequestedAt, current.Status.StopRequestedAt)
                                          .Set(x => x.Status.StopPhaseEnteredAt, current.Status.StopPhaseEnteredAt)
                                          .Set(x => x.Status.KillAllowedAt, current.Status.KillAllowedAt)
            );
        }

        await SendShutdownCommandAsync(current);
        await PushServerUpdateAsync(current);
    }

    private static bool ShutdownUnacknowledged(GameServerStatus status) => status.StopPhase == StopPhase.Ending && status.StopPhaseEnteredAt is null;

    private async Task SendShutdownCommandAsync(DomainGameServer server)
    {
        _shutdownSentAt[server.Id] = DateTime.UtcNow;
        if (TryOpenOwnedProcess(server.ServerProcess) is null)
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
