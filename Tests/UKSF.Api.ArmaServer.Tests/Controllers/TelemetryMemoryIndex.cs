using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using UKSF.Api.ArmaServer.Telemetry;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

internal sealed class TelemetryMemoryIndex : ITelemetryIndex
{
    private readonly ConcurrentDictionary<(string, int, int), TelemetryEntry> _entries = new();
    private readonly ConcurrentDictionary<string, TelemetryToken> _tokens = new();

    public bool FailInsert { get; set; }
    public TelemetryToken LastToken { get; private set; }

    public Task<TelemetryEntry> Get(string runId, int producerId, int segNo)
    {
        _entries.TryGetValue((runId, producerId, segNo), out var entry);
        return Task.FromResult(entry);
    }

    public Task<TelemetryEntry> Insert(TelemetryEntry entry) =>
        FailInsert
            ? Task.FromException<TelemetryEntry>(new System.IO.IOException("Index unavailable"))
            : Task.FromResult(_entries.GetOrAdd((entry.RunId, entry.ProducerId, entry.SegNo), entry));

    public Task SaveToken(TelemetryToken token)
    {
        LastToken = token;
        _tokens[token.Hash] = token;
        return Task.CompletedTask;
    }

    public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) =>
        Task.FromResult(_tokens.TryGetValue(hash, out var token) && token.RunId == runId && token.ProducerId == producerId && token.ExpiresAt > now);
}
