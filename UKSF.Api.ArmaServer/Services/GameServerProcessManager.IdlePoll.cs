using System.Net.Http.Headers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Parsing;
using static UKSF.Api.ArmaServer.Converters.PersistenceConversionHelpers;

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
            var response = await client.GetAsync($"http://127.0.0.1:{server.ApiPort}/server");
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
        Dictionary<string, object> polled;
        try
        {
            polled = ToDict(SqfNotationParser.ParseAndNormalize(body));
        }
        catch (FormatException)
        {
            return new IdleRoster(null, "status poll was malformed");
        }

        if (!polled.TryGetValue("players", out var players) || players is not List<object> roster)
        {
            return new IdleRoster(null, "status poll had no roster");
        }

        var names = new List<string>(roster.Count);
        foreach (var entry in roster)
        {
            if (entry is not string name || string.IsNullOrWhiteSpace(name))
            {
                return new IdleRoster(null, "status poll roster had an invalid player");
            }

            names.Add(name);
        }

        return new IdleRoster(names, null);
    }
}
