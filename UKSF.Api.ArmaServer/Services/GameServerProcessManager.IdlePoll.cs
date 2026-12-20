using System.Net.Http.Headers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Parsing;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    private readonly record struct IdleRoster(IReadOnlyList<string> Players, string Reason);

    private async Task<IdleRoster> ReadIdleRosterAsync(DomainGameServer server)
    {
        if (variablesService.GetFeatureState("SKIP_SERVER_STATUS"))
        {
            return new IdleRoster(null, "status poll is disabled");
        }

        using var client = httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
        client.Timeout = TimeSpan.FromSeconds(5);
        try
        {
            using var response = await client.GetAsync($"http://127.0.0.1:{server.ApiPort}/server");
            if (!response.IsSuccessStatusCode)
            {
                return new IdleRoster(null, $"status poll returned {(int)response.StatusCode}");
            }

            var body = await response.Content.ReadAsStringAsync();
            return string.IsNullOrWhiteSpace(body) ? new IdleRoster(null, "status poll was blank") : ParseIdleRoster(body);
        }
        catch (HttpRequestException)
        {
            return new IdleRoster(null, "status poll failed");
        }
        catch (TaskCanceledException)
        {
            return new IdleRoster(null, "status poll timed out");
        }
        catch (Exception exception)
        {
            logger.LogError($"Unexpected error polling '{server.Name}' before shutdown", exception);
            return new IdleRoster(null, "status poll failed");
        }
    }

    private static IdleRoster ParseIdleRoster(string body)
    {
        object parsed;
        try
        {
            parsed = SqfNotationParser.Parse(body);
        }
        catch (FormatException)
        {
            return new IdleRoster(null, "status poll was malformed");
        }

        if (parsed is not List<object> pairs || pairs.Any(entry => entry is not List<object> { Count: 2 } pair || pair[0] is not string))
        {
            return new IdleRoster(null, "status poll was malformed");
        }

        var rosters = pairs.Cast<List<object>>().Where(pair => (string)pair[0] == "players").ToList();
        if (rosters.Count != 1 || rosters[0][1] is not List<object> roster)
        {
            return new IdleRoster(null, rosters.Count > 1 ? "status poll had more than one roster" : "status poll had no roster");
        }

        if (roster.Any(entry => entry is not string name || string.IsNullOrWhiteSpace(name)))
        {
            return new IdleRoster(null, "status poll roster had an invalid player");
        }

        var idleChecks = pairs.Cast<List<object>>().Where(pair => (string)pair[0] == "checksIdleShutdown").Select(pair => pair[1]);
        if (roster.Count == 0 && !idleChecks.SequenceEqual([true]))
        {
            return new IdleRoster(null, "the server has not confirmed that it checks for players before shutdown");
        }

        return new IdleRoster(roster.Cast<string>().ToList(), null);
    }
}
