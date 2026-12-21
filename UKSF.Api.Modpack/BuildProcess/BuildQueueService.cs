using System.Collections.Concurrent;
using System.Threading.Channels;
using UKSF.Api.Core;
using UKSF.Api.Modpack.Models;

namespace UKSF.Api.Modpack.BuildProcess;

public interface IBuildQueueService
{
    void QueueBuild(DomainModpackBuild build);
    bool CancelQueued(string buildId);
    bool CancelLiveRunner(string buildId);
    Task CancelAll();
}

public class BuildQueueService : IBuildQueueService
{
    private readonly IBuildProcessorService _buildProcessorService;

    private readonly Channel<DomainModpackBuild> _channel =
        Channel.CreateUnbounded<DomainModpackBuild>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _liveRunners = new();
    private readonly IUksfLogger _logger;
    private readonly ConcurrentDictionary<string, DomainModpackBuild> _queuedBuilds = new();

    public BuildQueueService(IBuildProcessorService buildProcessorService, IUksfLogger logger)
    {
        _buildProcessorService = buildProcessorService;
        _logger = logger;

        _ = ProcessQueueAsync();
    }

    public void QueueBuild(DomainModpackBuild build)
    {
        _queuedBuilds.TryAdd(build.Id, build);
        _channel.Writer.TryWrite(build);
    }

    public bool CancelQueued(string buildId)
    {
        return _queuedBuilds.TryRemove(buildId, out _);
    }

    public bool CancelLiveRunner(string buildId)
    {
        if (!_liveRunners.TryGetValue(buildId, out var source))
        {
            return false;
        }

        try
        {
            source.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    public async Task CancelAll()
    {
        _logger.LogInfo($"Cancelling {_queuedBuilds.Count} queued builds and {_liveRunners.Count} live runners");
        _queuedBuilds.Clear();

        foreach (var source in _liveRunners.Values)
        {
            try
            {
                await source.CancelAsync();
            }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task ProcessQueueAsync()
    {
        await foreach (var build in _channel.Reader.ReadAllAsync())
        {
            using var source = new CancellationTokenSource();
            try
            {
                _logger.LogInfo($"Handing off queued build {build.Id}");
                if (_queuedBuilds.TryRemove(build.Id, out _))
                {
                    _liveRunners[build.Id] = source;
                    await RunContained(build, source);
                }
            }
            finally
            {
                _liveRunners.TryRemove(new KeyValuePair<string, CancellationTokenSource>(build.Id, source));
            }
        }
    }

    private async Task RunContained(DomainModpackBuild build, CancellationTokenSource source)
    {
        try
        {
            await _buildProcessorService.ProcessBuildWithErrorHandling(build, source);
        }
        catch (Exception exception)
        {
            _logger.LogError($"Build {build.Id} runner ended without a resolved result", exception);
        }
    }
}
