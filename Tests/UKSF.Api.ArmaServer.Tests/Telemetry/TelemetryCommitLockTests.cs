using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

[Collection("telemetry-spool")]
public sealed class TelemetryCommitLockTests : IDisposable
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    private readonly HeldIndex _index = new();
    private readonly TelemetrySpool _spool;

    public TelemetryCommitLockTests() => _spool = new TelemetrySpool(index: _index);

    private Task<(string Status, TelemetryReceipt Receipt)> Store(int segNo)
    {
        var body = TestSegments.Sealed("run", 1, segNo, "row" + segNo);
        return _spool.Service.Store("run", 1, segNo, TestSegments.Hash(body), new MemoryStream(body), CancellationToken.None);
    }

    [Fact]
    public async Task HeldCommit_DoesNotBlockADifferentSegment()
    {
        var held = Store(1);
        await _index.Reached.Task.WaitAsync(Bound);

        var other = await Store(2).WaitAsync(Bound);
        _index.Release.SetResult();

        other.Status.Should().Be("committed");
        (await held.WaitAsync(Bound)).Status.Should().Be("committed");
    }

    [Fact]
    public async Task SameSegmentTwice_YieldsOneCommittedAndOneDuplicate()
    {
        var first = Store(1);
        await _index.Reached.Task.WaitAsync(Bound);

        var second = Store(1);
        _index.Release.SetResult();
        var results = await Task.WhenAll(first, second).WaitAsync(Bound);

        results.Should().Contain(x => x.Status == "committed").And.Contain(x => x.Status == "duplicate");
    }

    public void Dispose() => _spool.Dispose();

    private sealed class HeldIndex : ITelemetryIndex
    {
        private readonly TelemetryMemoryIndex _inner = new();
        private int _gets;

        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<TelemetryEntry> Get(string runId, int producerId, int segNo, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _gets) == 1)
            {
                Reached.SetResult();
                await Release.Task;
            }

            return await _inner.Get(runId, producerId, segNo, cancellationToken);
        }

        public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo, CancellationToken cancellationToken = default) =>
            _inner.GetLocal(runId, producerId, segNo, cancellationToken);

        public Task<TelemetryInsertResult> Insert(TelemetryEntry entry, CancellationToken cancellationToken = default) =>
            _inner.Insert(entry, cancellationToken);

        public Task SaveToken(TelemetryToken token) => _inner.SaveToken(token);

        public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) => _inner.ValidToken(hash, runId, producerId, now);
    }
}
