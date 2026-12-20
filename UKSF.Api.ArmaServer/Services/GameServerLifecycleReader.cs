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
        var servers = gameServersContext.Get().ToList();
        if (servers.Count == 0)
        {
            return [];
        }

        var reports = (await _reports.Find(FilterDefinition<ServerLifecycleReport>.Empty).ToListAsync()).ToDictionary(report => report.ApiPort);
        var sessions = await LoadSessionsAsync(servers);
        var selected = servers.Select(server => SelectState(server, reports.GetValueOrDefault(server.ApiPort), ResolveSession(server, sessions))).ToList();
        var latestSaves = await LoadLatestSavesAsync(servers.Select(server => server.ApiPort).Distinct().ToList());
        var selectedRuns = selected.Select(item => item.SelectedRun).Where(run => run is not null).Distinct().ToList();
        var producersByRun = selectedRuns.Count == 0 ? new Dictionary<string, List<LifecycleProducer>>() : await LoadProducersByRunAsync(selectedRuns);

        return selected.Select(item => BuildLifecycle(item, latestSaves, producersByRun)).ToList();
    }

    private sealed record SelectedServerState(DomainGameServer Server, ServerLifecycleReport Report, LifecycleSession Session, string SelectedRun);

    private sealed record SessionProjection(
        string SessionId,
        string Server,
        string Mission,
        DateTime? MissionStarted,
        DateTime FirstBatchReceived,
        DateTime? MissionEnded
    );

    private sealed record SaveProjection(int ServerPort, string Key, string SaveId, DateTime SavedAt, List<string> MissionSessionIds);

    private static SelectedServerState SelectState(DomainGameServer server, ServerLifecycleReport stored, LifecycleSession session)
    {
        if (!SessionBelongsToProcess(server, session))
        {
            session = null;
        }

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

        return new SelectedServerState(server, report, session, report?.Run ?? session?.SessionId);
    }

    private static GameServerLifecycle BuildLifecycle(
        SelectedServerState state,
        IReadOnlyDictionary<int, SaveProjection> latestSaves,
        IReadOnlyDictionary<string, List<LifecycleProducer>> producersByRun
    )
    {
        var server = state.Server;
        var report = state.Report;
        var current = report?.Phases.LastOrDefault();
        var save = latestSaves.TryGetValue(server.ApiPort, out var latest)
            ? new LifecycleSave(
                latest.Key,
                latest.SaveId,
                latest.SavedAt,
                state.SelectedRun is not null && latest.MissionSessionIds.Contains(state.SelectedRun)
            )
            : null;
        var producers = state.SelectedRun is not null && producersByRun.TryGetValue(state.SelectedRun, out var list) ? list : [];

        return new GameServerLifecycle(
            server.Id,
            server.Name,
            server.ProcessId,
            server.ProcessStartedAt,
            server.HeadlessClients.Count,
            server.Status,
            server.LastSaveReport,
            state.Session,
            save,
            producers,
            report?.Run,
            report?.Goal,
            current?.Phase,
            current?.At,
            report?.Phases.Select(phase => new ReportedPhase(phase.Goal, phase.Phase, phase.At)).ToList() ?? [],
            report?.Producers.Select(producer => new ReportedProducer(producer.Id, producer.Role, producer.Seal, producer.DepartedSequence is not null))
                  .ToList() ??
            []
        );
    }

    private static LifecycleSession ResolveSession(DomainGameServer server, List<SessionProjection> sessions)
    {
        var sessionId = server.Status.CurrentMissionSessionId;
        var found = string.IsNullOrEmpty(sessionId)
            ? sessions.FirstOrDefault(x => x.Server == server.Name)
            : sessions.FirstOrDefault(x => x.SessionId == sessionId);
        return found is not null
            ? new LifecycleSession(found.SessionId, found.Mission, found.MissionStarted, found.MissionEnded)
            : (string.IsNullOrEmpty(sessionId) ? null : new LifecycleSession(sessionId, server.Status.Mission, null, null));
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

    private async Task<List<SessionProjection>> LoadSessionsAsync(IReadOnlyCollection<DomainGameServer> servers)
    {
        var sessionIds = servers.Select(x => x.Status.CurrentMissionSessionId).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
        var serverNames = servers.Where(x => string.IsNullOrEmpty(x.Status.CurrentMissionSessionId)).Select(x => x.Name).Distinct().ToList();
        var filters = new List<FilterDefinition<MissionSession>>();
        if (sessionIds.Count > 0) filters.Add(Builders<MissionSession>.Filter.In(x => x.SessionId, sessionIds));
        if (serverNames.Count > 0) filters.Add(Builders<MissionSession>.Filter.In(x => x.Server, serverNames));
        if (filters.Count == 0) return [];

        return await _sessions.Find(Builders<MissionSession>.Filter.Or(filters))
                              .SortByDescending(x => x.MissionStarted)
                              .ThenByDescending(x => x.FirstBatchReceived)
                              .Project(x => new SessionProjection(x.SessionId, x.Server, x.Mission, x.MissionStarted, x.FirstBatchReceived, x.MissionEnded))
                              .ToListAsync();
    }

    private async Task<Dictionary<int, SaveProjection>> LoadLatestSavesAsync(IReadOnlyCollection<int> apiPorts)
    {
        var saves = await _saves.Aggregate()
                                .Match(Builders<DomainPersistenceSession>.Filter.In(x => x.ServerPort, apiPorts))
                                .SortByDescending(x => x.SavedAt)
                                .Group(
                                    x => x.ServerPort,
                                    group => new SaveProjection(
                                        group.Key,
                                        group.First().Key,
                                        group.First().SaveId,
                                        group.First().SavedAt,
                                        group.First().MissionSessionIds
                                    )
                                )
                                .ToListAsync();
        return saves.ToDictionary(save => save.ServerPort);
    }

    private async Task<Dictionary<string, List<LifecycleProducer>>> LoadProducersByRunAsync(IReadOnlyCollection<string> runIds)
    {
        var uploads = await _segments.Aggregate()
                                     .Match(Builders<TelemetryEntry>.Filter.In(x => x.RunId, runIds))
                                     .Group(
                                         x => new { x.RunId, x.ProducerId },
                                         group => new
                                         {
                                             group.Key.RunId,
                                             group.Key.ProducerId,
                                             Segments = group.Count(),
                                             LastSegNo = group.Max(x => x.SegNo),
                                             Bytes = group.Sum(x => x.Bytes),
                                             LastUploadAt = group.Max(x => x.ReceivedAt)
                                         }
                                     )
                                     .ToListAsync();
        var tokens = await _tokens.Find(Builders<TelemetryToken>.Filter.In(x => x.RunId, runIds)).Project(x => new { x.RunId, x.ProducerId }).ToListAsync();

        var uploadsByRun = uploads.GroupBy(x => x.RunId).ToDictionary(g => g.Key, g => g.ToDictionary(x => x.ProducerId));
        var tokensByRun = tokens.GroupBy(x => x.RunId).ToDictionary(g => g.Key, g => g.Select(x => x.ProducerId).ToHashSet());
        var result = new Dictionary<string, List<LifecycleProducer>>(runIds.Count);
        foreach (var runId in runIds)
        {
            var runUploads = uploadsByRun.GetValueOrDefault(runId);
            var runTokens = tokensByRun.GetValueOrDefault(runId);
            var ids = (runUploads is null ? Enumerable.Empty<int>() : runUploads.Keys).Union(runTokens ?? Enumerable.Empty<int>()).Order();
            result[runId] = ids.Select(id =>
                                   {
                                       var upload = runUploads?.GetValueOrDefault(id);
                                       var tokenIssued = runTokens?.Contains(id) == true;
                                       return new LifecycleProducer(
                                           id,
                                           Role(id, tokenIssued),
                                           tokenIssued,
                                           upload?.Segments ?? 0,
                                           upload?.LastSegNo ?? 0,
                                           upload?.Bytes ?? 0,
                                           upload?.LastUploadAt
                                       );
                                   }
                               )
                               .ToList();
        }

        return result;
    }

    private static string Role(int producerId, bool tokenIssued) =>
        producerId == ServerProducerId ? "server" :
        tokenIssued                    ? "client" : "unknown";
}
