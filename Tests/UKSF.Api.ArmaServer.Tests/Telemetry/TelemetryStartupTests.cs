using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryStartupTests : IDisposable
{
    private readonly BlockingIndex _index = new();
    private readonly TelemetrySpool _spool;

    public TelemetryStartupTests() => _spool = new TelemetrySpool(index: _index);

    [Fact]
    public async Task HostStart_DoesNotWaitForTheCopyPass_AndStopCancelsItsIndexCall()
    {
        TestProcess.Sight();
        var launch = _spool.Launch(new TrackedProcess(4242, DateTime.UnixEpoch, "boot-a", 1));
        _spool.Write(launch, "run", 1, "1.seg.gz", TestSegments.Sealed("run", 1, 1, "row"));
        var startup = new TelemetryStartup(_spool.Service);

        await startup.StartAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        var token = await _index.InsertStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await startup.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        token.IsCancellationRequested.Should().BeTrue();
        _spool.Service.Launches.Read().Items.Should().ContainSingle();
    }

    public void Dispose() => _spool.Dispose();

    private sealed class BlockingIndex : ITelemetryIndex
    {
        private readonly TelemetryMemoryIndex _inner = new();

        public TaskCompletionSource<CancellationToken> InsertStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<TelemetryEntry> Get(string runId, int producerId, int segNo, CancellationToken cancellationToken = default) =>
            _inner.Get(runId, producerId, segNo, cancellationToken);

        public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo, CancellationToken cancellationToken = default) =>
            _inner.GetLocal(runId, producerId, segNo, cancellationToken);

        public async Task<TelemetryInsertResult> Insert(TelemetryEntry entry, CancellationToken cancellationToken = default)
        {
            InsertStarted.TrySetResult(cancellationToken);
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        }

        public Task SaveToken(TelemetryToken token) => _inner.SaveToken(token);

        public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) => _inner.ValidToken(hash, runId, producerId, now);
    }
}
