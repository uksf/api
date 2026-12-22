using System.Threading;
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

    public Task<TelemetryEntry> Get(string runId, int producerId, int segNo, CancellationToken cancellationToken = default)
    {
        _entries.TryGetValue((runId, producerId, segNo), out var entry);
        return Task.FromResult(entry);
    }

    public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo, CancellationToken cancellationToken = default) =>
        Get(runId, producerId, segNo);

    public Task<TelemetryInsertResult> Insert(TelemetryEntry entry, CancellationToken cancellationToken = default)
    {
        if (FailInsert) return Task.FromException<TelemetryInsertResult>(new System.IO.IOException("Index unavailable"));
        return Task.FromResult(
            _entries.TryAdd((entry.RunId, entry.ProducerId, entry.SegNo), entry)
                ? new TelemetryInsertResult("inserted", entry)
                : new TelemetryInsertResult("found", _entries[(entry.RunId, entry.ProducerId, entry.SegNo)])
        );
    }

    public Task SaveToken(TelemetryToken token)
    {
        LastToken = token;
        _tokens[token.Hash] = token;
        return Task.CompletedTask;
    }

    public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) =>
        Task.FromResult(_tokens.TryGetValue(hash, out var token) && token.RunId == runId && token.ProducerId == producerId && token.ExpiresAt > now);
}

internal sealed class UnconfirmedIndex : ITelemetryIndex
{
    public Task<TelemetryEntry> Get(string runId, int producerId, int segNo, CancellationToken cancellationToken = default) =>
        Task.FromResult<TelemetryEntry>(null);

    public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo, CancellationToken cancellationToken = default) =>
        Task.FromResult<TelemetryEntry>(null);

    public Task<TelemetryInsertResult> Insert(TelemetryEntry entry, CancellationToken cancellationToken = default) =>
        Task.FromResult<TelemetryInsertResult>(null);

    public Task SaveToken(TelemetryToken token) => Task.CompletedTask;

    public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) => Task.FromResult(false);
}
