using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.ResourceMonitor;

public interface IResourceMonitor
{
    bool Supported { get; }
    bool Storing { get; }
    void AddWatcher(string connectionId);
    void RemoveWatcher(string connectionId);
    IReadOnlyList<ResourceSample> Recent();
    ResourceSample Latest();
}

public class ResourceMonitorService(
    IGameServersContext gameServersContext,
    IResourceStore store,
    IResourceRunSummaryStore summaries,
    IHubContext<ResourcesHub, IResourcesClient> hub,
    IOptions<AppSettings> options,
    IClock clock,
    IUksfLogger logger
) : BackgroundService, IResourceMonitor
{
    private static readonly TimeSpan LiveWindow = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan EventRefresh = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan WarningEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SummaryEvery = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, byte> _watchers = new();
    private readonly ConcurrentQueue<ResourceSample> _recent = new();
    private readonly Dictionary<string, (DateTime At, string Level)> _persistedEvents = [];
    private readonly Dictionary<string, DateTime> _lastWarning = [];
    private DateTime _lastSummaryPass;

    public bool Supported => OperatingSystem.IsLinux();
    public bool Storing => Supported && options.Value.Environment == "Production";

    public void AddWatcher(string connectionId) => _watchers.TryAdd(connectionId, 0);

    public void RemoveWatcher(string connectionId) => _watchers.TryRemove(connectionId, out _);

    private ResourceSample _latest;

    public IReadOnlyList<ResourceSample> Recent() => _recent.ToList();

    public ResourceSample Latest() => _latest;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Supported)
        {
            return;
        }

        RunTracker runs = null;
        if (Storing)
        {
            try
            {
                await store.EnsureCollectionsAsync(stoppingToken);
                await store.CloseOpenEventsAsync(stoppingToken);
                runs = new RunTracker(await store.OpenOrRecentRunsAsync(clock.UtcNow(), stoppingToken));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError("Resource monitor could not prepare its collections", exception);
                runs = new RunTracker([]);
            }

            try
            {
                await store.EnsureSummaryIndexAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError("Resource monitor could not create its summary index", exception);
            }
        }

        var reader = new HostReader(HostRoots.Linux, HostReader.DriveSpace);
        var collector = new ResourceCollector(reader.Read, ManagedServers, runs);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(ResourceCollector.FastInterval));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await TickAsync(collector, stoppingToken);
            }
        }
        catch (OperationCanceledException) { }

        if (Storing)
        {
            foreach (var open in collector.Rules.CloseAll(clock.UtcNow()))
            {
                await Persist(() => store.SaveEventAsync(open, CancellationToken.None), "event");
            }
        }
    }

    private async Task TickAsync(ResourceCollector collector, CancellationToken stoppingToken)
    {
        TickResult result;
        try
        {
            var before = ThreadCpuMs();
            result = collector.Tick(clock.UtcNow(), !_watchers.IsEmpty);
            if (result is null)
            {
                return;
            }

            var cost = ThreadCpuMs() - before;
            foreach (var sample in new[] { result.Fast, result.Slow }.Where(sample => sample is not null))
            {
                sample.CollectorMs = cost;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Warn("read", $"Resource monitor sample failed: {exception.Message}");
            return;
        }

        Remember(result.Live);
        if (!_watchers.IsEmpty)
        {
            await Persist(() => hub.Clients.All.ReceiveResourceSample(result.Live), "broadcast");
        }

        if (!Storing)
        {
            return;
        }

        if (result.StoreFast)
        {
            await Persist(() => store.InsertSampleAsync(true, result.Fast, stoppingToken), "write");
        }

        if (result.Slow is not null)
        {
            await Persist(() => store.InsertSampleAsync(false, result.Slow, stoppingToken), "write");
        }

        foreach (var run in result.Runs)
        {
            await Persist(() => store.SaveRunAsync(run, stoppingToken), "write");
        }

        foreach (var resourceEvent in result.Events.Where(ShouldPersist))
        {
            await Persist(() => store.SaveEventAsync(resourceEvent, stoppingToken), "write");
        }

        if (result.Live.At - _lastSummaryPass >= SummaryEvery)
        {
            _lastSummaryPass = result.Live.At;
            await Persist(() => summaries.SummariseSettledRunsAsync(stoppingToken), "summary");
        }
    }

    private bool ShouldPersist(ResourceEvent resourceEvent)
    {
        var known = _persistedEvents.TryGetValue(resourceEvent.Id, out var persisted);
        var due = !known || resourceEvent.End is not null || persisted.Level != resourceEvent.Level || resourceEvent.LastSeen - persisted.At >= EventRefresh;
        if (!due)
        {
            return false;
        }

        if (resourceEvent.End is null)
        {
            _persistedEvents[resourceEvent.Id] = (resourceEvent.LastSeen, resourceEvent.Level);
        }
        else
        {
            _persistedEvents.Remove(resourceEvent.Id);
        }

        return true;
    }

    private IReadOnlyList<ManagedServer> ManagedServers()
    {
        var now = clock.UtcNow();
        return gameServersContext.Get()
                                 .Where(server => server.ProcessId is not null && server.ProcessStartedAt is not null)
                                 .Select(server => new ManagedServer(
                                             server.Id,
                                             server.Name,
                                             new TrackedProcess(server.ProcessId.Value, server.ProcessStartedAt.Value),
                                             server.HeadlessClients ?? [],
                                             server.Status is { Running: true } status && now - status.LastEventReceived < TimeSpan.FromMinutes(2)
                                                 ? status.Players?.Count
                                                 : null,
                                             server.Status?.Running == true   ? "running" :
                                             server.Status?.Launching == true ? "launching" : "starting"
                                         )
                                 )
                                 .ToList();
    }

    private void Remember(ResourceSample sample)
    {
        _latest = sample;
        _recent.Enqueue(
            new ResourceSample
            {
                At = sample.At,
                Interval = sample.Interval,
                Host = sample.Host,
                Groups = sample.Groups,
                Arma = sample.Arma,
                CollectorMs = sample.CollectorMs,
                Alerts = sample.Alerts
            }
        );
        while (_recent.TryPeek(out var oldest) && sample.At - oldest.At > LiveWindow)
        {
            _recent.TryDequeue(out _);
        }
    }

    private async Task Persist(Func<Task> action, string kind)
    {
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Warn(kind, $"Resource monitor {kind} failed: {exception.Message}");
        }
    }

    private void Warn(string kind, string message)
    {
        var now = clock.UtcNow();
        if (_lastWarning.TryGetValue(kind, out var last) && now - last < WarningEvery)
        {
            return;
        }

        _lastWarning[kind] = now;
        logger.LogWarning(message);
    }

    private static int? ThreadCpuMs()
    {
        var stat = ProcessReader.ParseStat(HostReader.TryRead("/proc/thread-self/stat"));
        return stat is null ? null : (int)(stat.CpuTicks * 10);
    }
}
