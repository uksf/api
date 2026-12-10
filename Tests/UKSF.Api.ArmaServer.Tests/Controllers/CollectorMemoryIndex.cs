using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using UKSF.Api.ArmaServer.Collector;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

internal sealed class CollectorMemoryIndex : ICollectorIndex
{
    private readonly ConcurrentDictionary<(string, int, int?), CollectorEntry> _entries = new();
    private readonly ConcurrentDictionary<string, CollectorToken> _tokens = new();

    private readonly TaskCompletionSource _bothReaders = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _readers;
    public bool SynchronizeReads { get; set; }
    public CollectorToken LastToken { get; private set; }

    public async Task<CollectorEntry> Get(string runId, int producerId, int? segNo)
    {
        _entries.TryGetValue((runId, producerId, segNo), out var entry);
        if (SynchronizeReads)
        {
            if (System.Threading.Interlocked.Increment(ref _readers) == 2) _bothReaders.SetResult();
            await _bothReaders.Task;
        }

        return entry;
    }

    public Task<CollectorEntry> Insert(CollectorEntry entry) => Task.FromResult(_entries.GetOrAdd((entry.RunId, entry.ProducerId, entry.SegNo), entry));

    public Task SaveToken(CollectorToken token)
    {
        LastToken = token;
        _tokens[token.Hash] = token;
        return Task.CompletedTask;
    }

    public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) =>
        Task.FromResult(_tokens.TryGetValue(hash, out var token) && token.RunId == runId && token.ProducerId == producerId && token.ExpiresAt > now);
}
