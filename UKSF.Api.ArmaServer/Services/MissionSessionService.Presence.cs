using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class MissionSessionService
{
    public async Task FinaliseKilledSessionAsync(string sessionId)
    {
        var session = sessionsContext.FindFirst(s => s.SessionId == sessionId);
        if (session is null)
        {
            logger.LogInfo($"FinaliseKilledSession: session '{sessionId}' not found, skipping");
            return;
        }

        if (session.MissionEnded.HasValue)
        {
            logger.LogInfo($"FinaliseKilledSession: session '{sessionId}' already ended, skipping");
            return;
        }

        var endTimestamp = session.LastEventReceived != default ? session.LastEventReceived : session.MissionStarted ?? DateTime.UtcNow;

        double? durationSeconds = session.MissionStarted.HasValue ? (endTimestamp - session.MissionStarted.Value).TotalSeconds : null;

        var openPresenceEntries = session.PlayerPresence.Select((p, i) => (Entry: p, Index: i)).Where(x => x.Entry.Disconnected is null).ToList();

        var updates = new List<UpdateDefinition<MissionSession>> { Builders<MissionSession>.Update.Set(x => x.MissionEnded, endTimestamp) };

        if (durationSeconds.HasValue)
        {
            updates.Add(Builders<MissionSession>.Update.Set(x => x.DurationSeconds, durationSeconds));
        }

        foreach (var (_, index) in openPresenceEntries)
        {
            updates.Add(Builders<MissionSession>.Update.Set(x => x.PlayerPresence[index].Disconnected, endTimestamp));
        }

        if (!await sessionsContext.FindAndUpdate(s => s.SessionId == sessionId && s.MissionEnded == null, Builders<MissionSession>.Update.Combine(updates)))
        {
            logger.LogInfo($"FinaliseKilledSession: session '{sessionId}' was claimed by another path, skipping");
            return;
        }

        logger.LogInfo($"FinaliseKilledSession: finalised session '{sessionId}' — closed {openPresenceEntries.Count} open player entries");
    }

    public async Task HandlePlayerConnectedAsync(string sessionId, string uid, string name, DateTime timestamp)
    {
        var existing = sessionsContext.FindFirst(s => s.SessionId == sessionId);
        if (existing is null)
        {
            return;
        }

        if (existing.PlayerPresence.Any(p => p.Uid == uid && (p.Connected - timestamp).Duration() < TimeSpan.FromMilliseconds(1)))
        {
            return;
        }

        await CloseOpenPresenceAsync(existing, uid, timestamp);

        var presence = new PlayerPresence
        {
            Uid = uid,
            Name = name,
            Connected = timestamp
        };
        var pushUpdate = Builders<MissionSession>.Update.Push(x => x.PlayerPresence, presence);
        await sessionsContext.Update(existing.Id, pushUpdate);
    }

    public async Task HandlePlayerDisconnectedAsync(string sessionId, string uid, DateTime timestamp)
    {
        var existing = sessionsContext.FindFirst(s => s.SessionId == sessionId);
        if (existing is null)
        {
            return;
        }

        await CloseOpenPresenceAsync(existing, uid, timestamp);
    }

    private async Task CloseOpenPresenceAsync(MissionSession session, string uid, DateTime timestamp)
    {
        var openIndex = session.PlayerPresence.FindLastIndex(p => p.Uid == uid && p.Disconnected is null);
        if (openIndex < 0)
        {
            return;
        }

        await sessionsContext.Update(session.Id, Builders<MissionSession>.Update.Set(x => x.PlayerPresence[openIndex].Disconnected, timestamp));
    }
}
