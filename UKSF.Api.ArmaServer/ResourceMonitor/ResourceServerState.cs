using MongoDB.Driver;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.ResourceMonitor;

public record HeadlessFps(string Name, int? Fps);

public record RunningServer(string Id, string Name, int? Fps, int AiCount, string Mission, DateTime? StartedAt, IReadOnlyList<HeadlessFps> Headless);

public static class FpsSeries
{
    public static int? Latest(IReadOnlyList<int> samples)
    {
        if (samples is null)
        {
            return null;
        }

        for (var index = samples.Count - 1; index >= 0; index--)
        {
            if (samples[index] > 0)
            {
                return samples[index];
            }
        }

        return null;
    }
}

public record MissionSpan(string Mission, string Server, DateTime Start, DateTime End)
{
    public static MissionSpan From(MissionSession session)
    {
        var end = session.MissionEnded ?? (session.LastBatchReceived > DateTime.MinValue ? session.LastBatchReceived : null);
        return session.MissionStarted is { } start && end is { } finish ? new MissionSpan(session.Mission, session.Server, start, finish) : null;
    }

    public static string NameFor(ResourceRun run, IReadOnlyList<MissionSpan> spans)
    {
        if (run.Kind != RunKinds.Op)
        {
            return null;
        }

        var end = run.End ?? DateTime.MaxValue;
        MissionSpan best = null;
        var bestOverlap = TimeSpan.Zero;
        foreach (var span in spans)
        {
            if (string.IsNullOrWhiteSpace(span.Mission) || !run.Instances.Contains(span.Server))
            {
                continue;
            }

            var overlap = Overlap(span.Start, span.End, run.Start, end);
            if (overlap <= TimeSpan.Zero)
            {
                continue;
            }

            if (best is null || overlap > bestOverlap || overlap == bestOverlap && span.Start > best.Start)
            {
                best = span;
                bestOverlap = overlap;
            }
        }

        return best?.Mission;
    }

    private static TimeSpan Overlap(DateTime start, DateTime end, DateTime runStart, DateTime runEnd)
    {
        var from = start > runStart ? start : runStart;
        var to = end < runEnd ? end : runEnd;
        return to > from ? to - from : TimeSpan.Zero;
    }
}

public record ServerReading(IReadOnlyList<RunningServer> Servers, long Revision);

public interface IResourceServerState
{
    List<RunningServer> Running();
    ServerReading Current();
    void ApplyMissions(IReadOnlyList<ResourceRun> runs, IReadOnlyList<ResourceRunSummary> summaries);
}

public class ResourceServerState(IGameServersContext servers, IMongoDatabase database) : IResourceServerState
{
    private static readonly FilterDefinitionBuilder<MissionSession> Filter = Builders<MissionSession>.Filter;
    private static readonly ProjectionDefinitionBuilder<MissionSession> Projection = Builders<MissionSession>.Projection;
    private readonly object _gate = new();
    private string _fingerprint = "";
    private long _revision;

    private IMongoCollection<MissionSession> Sessions => database.GetCollection<MissionSession>("missionSessions");

    public List<RunningServer> Running() => Current().Servers.ToList();

    public ServerReading Current()
    {
        var running = ReadRunning();
        var fingerprint = string.Join("|", running.OrderBy(server => server.Id, StringComparer.Ordinal).Select(Fingerprint));
        lock (_gate)
        {
            if (!string.Equals(fingerprint, _fingerprint, StringComparison.Ordinal))
            {
                _fingerprint = fingerprint;
                _revision++;
            }

            return new ServerReading(running, _revision);
        }
    }

    private List<RunningServer> ReadRunning()
    {
        var running = servers.Get().Where(server => server.Status is { Running: true }).ToList();
        var sessionIds = running.Select(server => server.Status.CurrentMissionSessionId).Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        var live = sessionIds.Count == 0
            ? []
            : Sessions.Find(Filter.In(session => session.SessionId, sessionIds) & Filter.Eq(session => session.MissionEnded, null))
                      .Project<MissionSession>(
                          Projection.Include(session => session.SessionId)
                                    .Include(session => session.Mission)
                                    .Include(session => session.MissionStarted)
                                    .Include(session => session.ServerFps)
                                    .Include(session => session.HeadlessClientPerformance)
                      )
                      .ToList()
                      .ToDictionary(session => session.SessionId);
        return running.Select(server => ToRunning(server, live.GetValueOrDefault(server.Status.CurrentMissionSessionId ?? string.Empty))).ToList();
    }

    public void ApplyMissions(IReadOnlyList<ResourceRun> runs, IReadOnlyList<ResourceRunSummary> summaries)
    {
        if (runs.Count == 0 || summaries.Count == 0)
        {
            return;
        }

        var from = runs.Min(run => run.Start);
        var to = runs.Max(run => run.End ?? DateTime.UtcNow);
        var instances = runs.SelectMany(run => run.Instances).Distinct().ToList();
        var endsAfterFrom = Filter.Gte(session => session.MissionEnded, from) |
                            Filter.Eq(session => session.MissionEnded, null) & Filter.Gte(session => session.LastBatchReceived, from);
        var spans = Sessions.Find(Filter.In(session => session.Server, instances) & Filter.Lte(session => session.MissionStarted, to) & endsAfterFrom)
                            .Project<MissionSession>(
                                Projection.Include(session => session.Mission)
                                          .Include(session => session.Server)
                                          .Include(session => session.MissionStarted)
                                          .Include(session => session.MissionEnded)
                                          .Include(session => session.LastBatchReceived)
                            )
                            .ToList()
                            .Select(MissionSpan.From)
                            .Where(span => span is not null)
                            .ToList();
        foreach (var summary in summaries)
        {
            var run = runs.FirstOrDefault(item => item.Id == summary.RunId);
            summary.Mission = run is null ? null : MissionSpan.NameFor(run, spans);
        }
    }

    private static RunningServer ToRunning(DomainGameServer server, MissionSession session) =>
        new(
            server.Id,
            server.Name,
            FpsSeries.Latest(session?.ServerFps),
            server.Status.AiCount,
            First(session?.Mission, server.Status.Mission),
            session?.MissionStarted,
            (session?.HeadlessClientPerformance ?? []).Select(client => new HeadlessFps(client.Name, FpsSeries.Latest(client.Fps))).ToList()
        );

    private static string First(params string[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static string Fingerprint(RunningServer server)
    {
        var clients = string.Join(",", server.Headless.OrderBy(client => client.Name, StringComparer.Ordinal).Select(client => $"{client.Name}:{client.Fps}"));
        return $"{server.Id}:{server.Name}:{server.Fps}:{server.AiCount}:{server.Mission}:{server.StartedAt:o}:{clients}";
    }
}
