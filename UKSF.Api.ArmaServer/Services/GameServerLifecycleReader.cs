using MongoDB.Driver;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.ArmaServer.Telemetry;

namespace UKSF.Api.ArmaServer.Services;

public sealed record LifecycleSession(string SessionId, string Mission, DateTime? Started, DateTime? Ended);

public sealed record LifecycleProducer(int ProducerId, string Role, bool TokenIssued, int Segments, int LastSegNo, long Bytes, DateTime? LastUploadAt);

public sealed record LifecycleSave(string Key, string SaveId, DateTime SavedAt, bool InSession);

public sealed record ReportedPhase(string Goal, string Phase, DateTime At);

public sealed record ReportedProducer(int Id, string Role, string Seal, bool Departed);

public sealed record GameServerLifecycle(
    string ServerId,
    string Name,
    int? ProcessId,
    DateTime? ProcessStartedAt,
    int HeadlessClientProcesses,
    GameServerStatus Status,
    SaveReport LastSaveReport,
    LifecycleSession Session,
    LifecycleSave LastSave,
    IReadOnlyList<LifecycleProducer> Producers,
    string Run = null,
    string Goal = null,
    string Phase = null,
    DateTime? PhaseAt = null,
    IReadOnlyList<ReportedPhase> Phases = null,
    IReadOnlyList<ReportedProducer> ReportedProducers = null
);

public interface IGameServerLifecycleReader
{
    Task<List<GameServerLifecycle>> ReadAsync();
}

public sealed class GameServerLifecycleReader(IGameServersContext gameServersContext, IMongoDatabase database) : IGameServerLifecycleReader
{
    private const int ServerProducerId = 1;

    private readonly IMongoCollection<MissionSession> _sessions = database.GetCollection<MissionSession>("missionSessions");
    private readonly IMongoCollection<TelemetryEntry> _segments = database.GetCollection<TelemetryEntry>("telemetrySegments");
    private readonly IMongoCollection<TelemetryToken> _tokens = database.GetCollection<TelemetryToken>("telemetryTokens");
    private readonly IMongoCollection<DomainPersistenceSession> _saves = database.GetCollection<DomainPersistenceSession>("persistenceSessions");
    private readonly IMongoCollection<ServerLifecycleReport> _reports = database.GetCollection<ServerLifecycleReport>(GameServerLifecycleReports.Collection);

    public async Task<List<GameServerLifecycle>> ReadAsync()
    {
        var result = new List<GameServerLifecycle>();
        var reports = (await _reports.Find(FilterDefinition<ServerLifecycleReport>.Empty).ToListAsync()).ToDictionary(report => report.ApiPort);
        foreach (var server in gameServersContext.Get())
        {
            var session = await LatestSessionAsync(server);
            if (!SessionBelongsToProcess(server, session))
            {
                session = null;
            }

            var stored = reports.GetValueOrDefault(server.ApiPort);
            var report = ReportBelongsToProcess(server, stored) ? stored : null;
            if (report is not null &&
                session is not null &&
                session.SessionId != report.Run &&
                session.Started is { } sessionStarted &&
                sessionStarted > report.RunAt)
            {
                report = null;
            }

            if (report is not null && session is not null && session.SessionId != report.Run)
            {
                session = null;
            }

            var selectedRun = report?.Run ?? session?.SessionId;
            var current = report?.Phases.LastOrDefault();
            result.Add(
                new GameServerLifecycle(
                    server.Id,
                    server.Name,
                    server.ProcessId,
                    server.ProcessStartedAt,
                    server.HeadlessClients.Count,
                    server.Status,
                    server.LastSaveReport,
                    session,
                    await LastSaveAsync(server.ApiPort, selectedRun),
                    selectedRun is null ? [] : await ProducersAsync(selectedRun),
                    report?.Run,
                    report?.Goal,
                    current?.Phase,
                    current?.At,
                    report?.Phases.Select(phase => new ReportedPhase(phase.Goal, phase.Phase, phase.At)).ToList() ?? [],
                    report?.Producers.Select(producer => new ReportedProducer(producer.Id, producer.Role, producer.Seal, producer.DepartedSequence is not null))
                          .ToList() ??
                    []
                )
            );
        }

        return result;
    }

    private static bool ReportBelongsToProcess(DomainGameServer server, ServerLifecycleReport report) =>
        report is not null &&
        report.Run is { Length: > 0 } &&
        server.ProcessId is not null &&
        server.ProcessStartedAt is { } started &&
        report.RunAt >= started;

    private static bool SessionBelongsToProcess(DomainGameServer server, LifecycleSession session)
    {
        if (session is null)
        {
            return false;
        }

        if (server.ProcessId is null)
        {
            return true;
        }

        if (server.ProcessStartedAt is not { } started)
        {
            return false;
        }

        return session.Started is not { } sessionStarted || sessionStarted >= started;
    }

    private async Task<LifecycleSession> LatestSessionAsync(DomainGameServer server)
    {
        var sessionId = server.Status.CurrentMissionSessionId;
        var filter = string.IsNullOrEmpty(sessionId)
            ? Builders<MissionSession>.Filter.Eq(x => x.Server, server.Name)
            : Builders<MissionSession>.Filter.Eq(x => x.SessionId, sessionId);
        var found = await _sessions.Find(filter)
                                   .SortByDescending(x => x.MissionStarted)
                                   .ThenByDescending(x => x.FirstBatchReceived)
                                   .Project(x => new LifecycleSession(x.SessionId, x.Mission, x.MissionStarted, x.MissionEnded))
                                   .FirstOrDefaultAsync();
        return found ?? (string.IsNullOrEmpty(sessionId) ? null : new LifecycleSession(sessionId, server.Status.Mission, null, null));
    }

    private async Task<LifecycleSave> LastSaveAsync(int apiPort, string sessionId)
    {
        var save = await _saves.Find(x => x.ServerPort == apiPort)
                               .SortByDescending(x => x.SavedAt)
                               .Project(x => new
                                   {
                                       x.Key,
                                       x.SaveId,
                                       x.SavedAt,
                                       x.MissionSessionIds
                                   }
                               )
                               .FirstOrDefaultAsync();
        return save is null
            ? null
            : new LifecycleSave(save.Key, save.SaveId, save.SavedAt, sessionId is not null && save.MissionSessionIds.Contains(sessionId));
    }

    private async Task<List<LifecycleProducer>> ProducersAsync(string runId)
    {
        var uploads = await _segments.Aggregate()
                                     .Match(x => x.RunId == runId)
                                     .Group(
                                         x => x.ProducerId,
                                         group => new
                                         {
                                             ProducerId = group.Key,
                                             Segments = group.Count(),
                                             LastSegNo = group.Max(x => x.SegNo),
                                             Bytes = group.Sum(x => x.Bytes),
                                             LastUploadAt = group.Max(x => x.ReceivedAt)
                                         }
                                     )
                                     .ToListAsync();
        var tokens = (await _tokens.Distinct(x => x.ProducerId, Builders<TelemetryToken>.Filter.Eq(x => x.RunId, runId)).ToListAsync()).ToHashSet();
        var ids = uploads.Select(x => x.ProducerId).Union(tokens).Order();
        return ids.Select(id =>
                      {
                          var upload = uploads.FirstOrDefault(x => x.ProducerId == id);
                          return new LifecycleProducer(
                              id,
                              Role(id, tokens.Contains(id)),
                              tokens.Contains(id),
                              upload?.Segments ?? 0,
                              upload?.LastSegNo ?? 0,
                              upload?.Bytes ?? 0,
                              upload?.LastUploadAt
                          );
                      }
                  )
                  .ToList();
    }

    private static string Role(int producerId, bool tokenIssued) =>
        producerId == ServerProducerId ? "server" :
        tokenIssued                    ? "client" : "unknown";
}
