using System.Net.Http.Headers;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    private async Task PruneDeadHeadlessClients(DomainGameServer gameServer)
    {
        var alive = gameServer.HeadlessClients.Where(headlessClient => TryOpenOwnedProcess(headlessClient) is not null).ToList();
        if (alive.Count == gameServer.HeadlessClients.Count)
        {
            return;
        }

        gameServer.HeadlessClients = alive;
        await gameServersContext.Update(gameServer.Id, GameServerStatusObservation.HeadlessClients(alive));
    }

    private async Task<string> ReadStatusPoll(DomainGameServer gameServer)
    {
        using var client = httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
        client.Timeout = TimeSpan.FromSeconds(5);
        try
        {
            var response = await client.GetAsync($"http://127.0.0.1:{gameServer.ApiPort}/server");
            if (!response.IsSuccessStatusCode)
            {
                var statusCode = (int)response.StatusCode;
                if (statusCode is not (502 or 503 or 504))
                {
                    var errorBody = await response.Content.ReadAsStringAsync();
                    logger.LogWarning($"Status endpoint returned {statusCode} for '{gameServer.Name}': {errorBody}");
                }

                return null;
            }

            var content = await response.Content.ReadAsStringAsync();
            return string.IsNullOrWhiteSpace(content) ? null : content;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TaskCanceledException)
        {
            return null;
        }
        catch (Exception exception)
        {
            logger.LogError($"Unexpected error getting game server status for '{gameServer.Name}'", exception);
            return null;
        }
    }

    private void OverlayRecentHeartbeat(DomainGameServer gameServer, HashSet<string> observed)
    {
        if (!StatusCache.TryGetValue(gameServer.Id, out var cachedStatus) || cachedStatus.LastEventReceived <= DateTime.UtcNow.AddSeconds(-30))
        {
            return;
        }

        gameServer.Status.Map = cachedStatus.Map;
        gameServer.Status.Mission = cachedStatus.Mission;
        gameServer.Status.Players = cachedStatus.Players;
        gameServer.Status.Uptime = cachedStatus.Uptime;
        gameServer.Status.ParsedUptime = cachedStatus.ParsedUptime;
        gameServer.Status.StartedAt = cachedStatus.StartedAt;
        gameServer.Status.EntityCount = cachedStatus.EntityCount;
        gameServer.Status.AiCount = cachedStatus.AiCount;
        gameServer.Status.HeadlessClientCount = cachedStatus.HeadlessClientCount;
        gameServer.Status.MaxPlayers = cachedStatus.MaxPlayers;
        gameServer.Status.Running = cachedStatus.Running;
        gameServer.Status.Launching = cachedStatus.Launching;
        gameServer.Status.LastEventReceived = cachedStatus.LastEventReceived;
        observed.UnionWith(["map", "mission", "players", "uptime", "entityCount", "aiCount", "headlessClientCount", "lastEventReceived"]);
        if (cachedStatus.StartedAt is not null)
        {
            observed.Add("startedAt");
        }
    }
}
