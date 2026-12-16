using Microsoft.AspNetCore.Mvc;
using UKSF.Api.ArmaServer.ResourceMonitor;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;

namespace UKSF.Api.ArmaServer.Controllers;

public record ResourcesLive(
    bool Supported,
    bool Storing,
    IReadOnlyList<ResourceSample> Samples,
    ResourceSample Latest,
    IReadOnlyList<RunningServer> Servers,
    long ServersRevision,
    DateTime? ServersSampleAt = null
);

[Route("resources")]
[Permissions(Permissions.Admin)]
public class ResourcesController(IResourceMonitor monitor, IResourceStore store, IResourceRunSummaryStore summaries, IResourceServerState servers)
    : ControllerBase
{
    public static readonly TimeSpan MaxRange = TimeSpan.FromDays(31);
    public static readonly TimeSpan FastRangeLimit = TimeSpan.FromHours(6);

    [HttpGet("live")]
    public ResourcesLive Live()
    {
        var seen = monitor.Latest();
        var reading = servers.Current();
        var latest = monitor.Latest();
        DateTime? sampleAt = seen is not null && latest?.At == seen.At ? seen.At : null;
        return new(monitor.Supported, monitor.Storing, monitor.Recent(), latest, reading.Servers, reading.Revision, sampleAt);
    }

    [HttpGet("runs")]
    public async Task<List<ResourceRun>> Runs([FromQuery] int limit = 200) => monitor.Storing ? await store.RunsAsync(Math.Clamp(limit, 1, 500)) : [];

    [HttpGet("runs/summary")]
    public async Task<List<ResourceRunSummary>> RunSummaries([FromQuery] int limit = 200)
    {
        if (!monitor.Storing)
        {
            return [];
        }

        var runs = await store.RunsAsync(Math.Clamp(limit, 1, 500));
        var list = await summaries.SummariesAsync(runs);
        servers.ApplyMissions(runs, list);
        return list;
    }

    [HttpGet("events")]
    public async Task<List<ResourceEvent>> Events([FromQuery] DateTime from, [FromQuery] DateTime to)
    {
        var (start, end) = Range(from, to);
        return monitor.Storing ? await store.EventsAsync(start, end) : [];
    }

    [HttpGet("history")]
    public async Task<ResourceHistory> History([FromQuery] DateTime from, [FromQuery] DateTime to)
    {
        var (start, end) = Range(from, to);
        if (!monitor.Storing)
        {
            return new ResourceHistory();
        }

        var fast = end - start <= FastRangeLimit ? await store.SamplesAsync(true, start, end) : [];
        var slow = await store.SamplesAsync(false, start, end);
        return ResourceHistory.Build(ResourceHistory.Merge(fast, slow), start, end);
    }

    [HttpGet("sample")]
    public async Task<ResourceSample> Sample([FromQuery] DateTime at) => monitor.Storing ? await store.NearestSampleAsync(at.ToUniversalTime()) : null;

    private static (DateTime From, DateTime To) Range(DateTime from, DateTime to)
    {
        var start = from.ToUniversalTime();
        var end = to.ToUniversalTime();
        if (end <= start || end - start > MaxRange)
        {
            throw new BadRequestException($"The range must be positive and at most {MaxRange.TotalDays} days");
        }

        return (start, end);
    }
}
