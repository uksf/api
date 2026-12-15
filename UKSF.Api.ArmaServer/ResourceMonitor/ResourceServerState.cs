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

public record MissionSpan(string Mission, DateTime Start, DateTime? End)
{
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
            if (string.IsNullOrWhiteSpace(span.Mission))
            {
                continue;
            }

            var overlap = Overlap(span.Start, span.End ?? DateTime.MaxValue, run.Start, end);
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

public interface IResourceServerState
{
    List<RunningServer> Running();
    void ApplyMissions(IReadOnlyList<ResourceRun> runs, IReadOnlyList<ResourceRunSummary> summaries);
}

public class ResourceServerState(IGameServersContext servers, IMissionSessionsContext sessions, IMongoDatabase database) : IResourceServerState
{
    public List<RunningServer> Running() => servers.Get().Where(server => server.Status is { Running: true }).Select(ToRunning).ToList();

    public void ApplyMissions(IReadOnlyList<ResourceRun> runs, IReadOnlyList<ResourceRunSummary> summaries)
    {
        if (runs.Count == 0 || summaries.Count == 0)
        {
            return;
        }

        var from = runs.Min(run => run.Start).AddDays(-1);
        var to = runs.Max(run => run.End ?? DateTime.UtcNow);
        var spans = database.GetCollection<MissionSession>("missionSessions")
                            .Find(
                                Builders<MissionSession>.Filter.Gte(session => session.MissionStarted, from) &
                                Builders<MissionSession>.Filter.Lte(session => session.MissionStarted, to)
                            )
                            .ToList()
                            .Where(session => session.MissionStarted is not null)
                            .Select(session => new MissionSpan(session.Mission, session.MissionStarted.Value, session.MissionEnded))
                            .ToList();
        foreach (var summary in summaries)
        {
            var run = runs.FirstOrDefault(item => item.Id == summary.RunId);
            summary.Mission = run is null ? null : MissionSpan.NameFor(run, spans);
        }
    }

    private RunningServer ToRunning(DomainGameServer server)
    {
        var session = string.IsNullOrEmpty(server.Status.CurrentMissionSessionId)
            ? null
            : sessions.FindFirst(item => item.SessionId == server.Status.CurrentMissionSessionId);
        return new RunningServer(
            server.Id,
            server.Name,
            FpsSeries.Latest(session?.ServerFps),
            server.Status.AiCount,
            First(session?.Mission, server.Status.Mission),
            session?.MissionStarted,
            (session?.HeadlessClientPerformance ?? []).Select(client => new HeadlessFps(client.Name, FpsSeries.Latest(client.Fps))).ToList()
        );
    }

    private static string First(params string[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}
