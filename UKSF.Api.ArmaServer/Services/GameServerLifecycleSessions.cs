using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public sealed partial class GameServerLifecycleReader
{
    private async Task<List<SessionProjection>> LoadSessionsAsync(IReadOnlyCollection<DomainGameServer> servers)
    {
        var sessionIds = servers.Select(x => x.Status.CurrentMissionSessionId).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
        var serverNames = servers.Where(x => string.IsNullOrEmpty(x.Status.CurrentMissionSessionId)).Select(x => x.Name).Distinct().ToList();
        var found = new List<SessionProjection>();
        if (sessionIds.Count > 0)
        {
            found.AddRange(await LoadSessionsByIdAsync(sessionIds));
        }

        if (serverNames.Count > 0)
        {
            found.AddRange(await LoadNewestSessionPerServerAsync(serverNames));
        }

        return found;
    }

    private Task<List<SessionProjection>> LoadSessionsByIdAsync(IReadOnlyCollection<string> sessionIds) =>
        _sessions.Find(Builders<MissionSession>.Filter.In(x => x.SessionId, sessionIds))
                 .SortByDescending(x => x.MissionStarted)
                 .ThenByDescending(x => x.FirstEventReceived)
                 .Project(x => new SessionProjection(x.SessionId, x.Server, x.Mission, x.MissionStarted, x.FirstEventReceived, x.MissionEnded))
                 .ToListAsync();

    private Task<List<SessionProjection>> LoadNewestSessionPerServerAsync(IReadOnlyCollection<string> serverNames) =>
        _sessions.Aggregate()
                 .Match(Builders<MissionSession>.Filter.In(x => x.Server, serverNames))
                 .SortByDescending(x => x.MissionStarted)
                 .ThenByDescending(x => x.FirstEventReceived)
                 .Group(
                     x => x.Server,
                     group => new SessionProjection(
                         group.First().SessionId,
                         group.Key,
                         group.First().Mission,
                         group.First().MissionStarted,
                         group.First().FirstEventReceived,
                         group.First().MissionEnded
                     )
                 )
                 .ToListAsync();
}
