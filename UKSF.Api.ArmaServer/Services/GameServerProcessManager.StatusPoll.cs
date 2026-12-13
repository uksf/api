using System.Net.Http.Headers;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    private async Task PruneDeadHeadlessClients(DomainGameServer gameServer)
    {
        await CopyGoneHeadlessClients(gameServer);
        var alive = gameServer.HeadlessClients.Where(headlessClient => processUtilities.Probe(headlessClient).State != OwnedProcessState.Gone).ToList();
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

    private static bool HasStatusFields(IReadOnlyDictionary<string, object> data) =>
        data.ContainsKey("map") ||
        data.ContainsKey("mission") ||
        data.ContainsKey("players") ||
        data.ContainsKey("uptime") ||
        data.ContainsKey("entityCount") ||
        data.ContainsKey("aiCount") ||
        data.ContainsKey("headlessClientCount");

    private void OverlayRecentHeartbeat(DomainGameServer gameServer, HashSet<string> observed)
    {
        if (!StatusCache.TryGetValue(gameServer.Id, out var cachedStatus) ||
            !_heartbeatObserved.TryGetValue(gameServer.Id, out var sent) ||
            cachedStatus.LastEventReceived <= DateTime.UtcNow.AddSeconds(-30))
        {
            return;
        }

        CopySent(gameServer.Status, cachedStatus, sent, observed);
    }

    private static void CopySent(GameServerStatus target, GameServerStatus source, IReadOnlySet<string> sent, HashSet<string> observed)
    {
        if (sent.Contains("map"))
        {
            target.Map = source.Map;
            observed.Add("map");
        }

        if (sent.Contains("mission"))
        {
            target.Mission = source.Mission;
            observed.Add("mission");
        }

        if (sent.Contains("players"))
        {
            target.Players = source.Players?.ToList() ?? [];
            observed.Add("players");
        }

        if (sent.Contains("uptime"))
        {
            target.Uptime = source.Uptime;
            target.ParsedUptime = source.ParsedUptime;
            observed.Add("uptime");
        }

        if (sent.Contains("startedAt"))
        {
            target.StartedAt = source.StartedAt;
            observed.Add("startedAt");
        }

        if (sent.Contains("entityCount"))
        {
            target.EntityCount = source.EntityCount;
            observed.Add("entityCount");
        }

        if (sent.Contains("aiCount"))
        {
            target.AiCount = source.AiCount;
            observed.Add("aiCount");
        }

        if (sent.Contains("headlessClientCount"))
        {
            target.HeadlessClientCount = source.HeadlessClientCount;
            observed.Add("headlessClientCount");
        }
    }
}
