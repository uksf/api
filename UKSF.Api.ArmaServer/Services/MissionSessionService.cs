using MongoDB.Driver;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.Services;

public interface IMissionSessionService
{
    Task<MissionSession> GetSessionAsync(string sessionId);
    Task HandleMissionStartedAsync(string sessionId, string mission, string map, string server, DateTime timestamp);
    Task HandleMissionEndedAsync(string sessionId, double durationSeconds, DateTime timestamp);
    Task HandlePlayerConnectedAsync(string sessionId, string uid, string name, DateTime timestamp);
    Task HandlePlayerDisconnectedAsync(string sessionId, string uid, DateTime timestamp);
    Task FinaliseKilledSessionAsync(string sessionId);
    Task RecordPerformanceAsync(string sessionId, int? serverFps, IReadOnlyList<HeadlessClientFps> headless, DateTime reportedAt);
}

public partial class MissionSessionService(IMissionSessionsContext sessionsContext, IUksfLogger logger) : IMissionSessionService
{
    public Task<MissionSession> GetSessionAsync(string sessionId)
    {
        return Task.FromResult(sessionsContext.FindFirst(s => s.SessionId == sessionId));
    }

    public async Task HandleMissionStartedAsync(string sessionId, string mission, string map, string server, DateTime timestamp)
    {
        var existing = sessionsContext.FindFirst(s => s.SessionId == sessionId);
        if (existing is not null)
        {
            var update = Builders<MissionSession>.Update.Set(x => x.MissionStarted, timestamp).Set(x => x.Server, server);
            if (string.IsNullOrEmpty(existing.Mission) && !string.IsNullOrEmpty(mission))
            {
                update = update.Set(x => x.Mission, mission).Set(x => x.Map, map);
            }

            await sessionsContext.Update(existing.Id, update);
            return;
        }

        await sessionsContext.Add(
            new MissionSession
            {
                SessionId = sessionId,
                Mission = mission,
                Map = map,
                Server = server,
                FirstEventReceived = timestamp,
                LastEventReceived = timestamp,
                MissionStarted = timestamp
            }
        );
    }

    public async Task HandleMissionEndedAsync(string sessionId, double durationSeconds, DateTime timestamp)
    {
        var existing = sessionsContext.FindFirst(s => s.SessionId == sessionId);
        if (existing is null)
        {
            var endedBeforeStart = Builders<MissionSession>.Update.SetOnInsert(x => x.SessionId, sessionId)
                                                           .Set(x => x.MissionEnded, timestamp)
                                                           .Set(x => x.DurationSeconds, durationSeconds);
            await sessionsContext.Upsert(s => s.SessionId == sessionId, endedBeforeStart);
            return;
        }

        var naturalEnd = Builders<MissionSession>.Update.Set(x => x.MissionEnded, timestamp).Set(x => x.DurationSeconds, durationSeconds);
        await sessionsContext.Update(existing.Id, naturalEnd);
    }

    public async Task RecordPerformanceAsync(string sessionId, int? serverFps, IReadOnlyList<HeadlessClientFps> headless, DateTime reportedAt)
    {
        var session = sessionsContext.FindFirst(s => s.SessionId == sessionId);
        if (session is null)
        {
            return;
        }

        var update = Builders<MissionSession>.Update.Set(x => x.LastEventReceived, reportedAt);
        if (serverFps is { } fps)
        {
            update = update.Set(x => x.LatestServerFps, fps);
        }

        if (headless is not null)
        {
            update = update.Set(x => x.LatestHeadlessFps, headless.ToList());
        }

        await sessionsContext.Update(session.Id, update);
    }
}
