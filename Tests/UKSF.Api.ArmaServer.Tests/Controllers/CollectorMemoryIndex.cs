using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using UKSF.Api.ArmaServer.Collector;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

internal sealed class CollectorMemoryIndex : ICollectorIndex
{
    private readonly ConcurrentDictionary<(string, int, int?), CollectorEntry> _entries = new();
    private readonly ConcurrentDictionary<string, CollectorToken> _tokens = new();

    public Task<CollectorEntry> Get(string runId, int producerId, int? segNo) => Task.FromResult(_entries.GetValueOrDefault((runId, producerId, segNo)));

    public Task<CollectorEntry> Insert(CollectorEntry entry) => Task.FromResult(_entries.GetOrAdd((entry.RunId, entry.ProducerId, entry.SegNo), entry));

    public Task SaveToken(CollectorToken token)
    {
        _tokens[token.Hash] = token;
        return Task.CompletedTask;
    }

    public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) =>
        Task.FromResult(_tokens.TryGetValue(hash, out var token) && token.RunId == runId && token.ProducerId == producerId && token.ExpiresAt > now);
}
