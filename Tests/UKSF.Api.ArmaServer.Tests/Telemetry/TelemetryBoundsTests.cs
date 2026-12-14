using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryBoundsTests : IDisposable
{
    private readonly TelemetrySpool _spool;
    private readonly StallFirstInsert _index = new();

    public TelemetryBoundsTests() => _spool = new TelemetrySpool(index: _index);

    private static byte[] Oversized()
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(TestSegments.Lines("run", 1, 2, "big")));
            var zeros = new byte[1024 * 1024];
            for (var written = 0L; written <= 64L * 1024 * 1024; written += zeros.Length) gzip.Write(zeros);
        }

        return output.ToArray();
    }

    private static byte[] LongHeader() => TelemetrySegment.Seal(Encoding.UTF8.GetBytes("H\trun\t1\tdedi\t2\t" + new string('7', 5000) + "\t0\t0\nS\trow\n"));

    private Task<(string Status, TelemetryReceipt Receipt)> Put(byte[] body) =>
        _spool.Service.Store("run", 1, 2, TestSegments.Hash(body), new MemoryStream(body), CancellationToken.None);

    [Fact]
    public async Task PutWhoseDecodedBodyExceedsTheCap_GetsNoReceipt()
    {
        var result = await Put(Oversized());

        result.Should().Be(("badFormat", (TelemetryReceipt)null));
        (await _index.Get("run", 1, 2)).Should().BeNull();
    }

    [Fact]
    public async Task PutWhoseHeaderLineExceedsTheCap_GetsNoReceipt()
    {
        var result = await Put(LongHeader());

        result.Should().Be(("badFormat", (TelemetryReceipt)null));
        (await _index.Get("run", 1, 2)).Should().BeNull();
    }

    [Fact]
    public async Task CopyOfAnOversizedSegment_StaysPendingWithAWarning()
    {
        TestProcess.Sight();
        var launch = _spool.Launch(new TrackedProcess(4242, DateTime.UnixEpoch, "boot-a", 1));
        var source = _spool.Write(launch, "run", 1, "2.seg.gz", Oversized());
        var longHeader = _spool.Write(launch, "run", 1, "3.open", Encoding.UTF8.GetBytes("H\trun\t1\tdedi\t3\t" + new string('7', 5000) + "\t0\t0\nS\trow\n"));

        await _spool.Pass();

        File.Exists(source).Should().BeTrue();
        File.Exists(longHeader).Should().BeTrue();
        (await _index.Get("run", 1, 2)).Should().BeNull();
        (await _index.Get("run", 1, 3)).Should().BeNull();
        _spool.Warnings.Should().Contain(x => x.Contains(source)).And.Contain(x => x.Contains(longHeader));
    }

    [Fact]
    public async Task StalledFirstLaunch_DoesNotBlockAHealthySibling()
    {
        _index.Stall = true;
        _spool.Service.LaunchAttempt = TimeSpan.FromSeconds(1);
        TestProcess.Sight();
        var first = _spool.Launch(new TrackedProcess(4242, DateTime.UnixEpoch, "boot-a", 1));
        var second = _spool.Launch(new TrackedProcess(4243, DateTime.UnixEpoch, "boot-a", 2));
        _spool.Write(first, "run", 1, "1.seg.gz", TestSegments.Sealed("run", 1, 1, "first"));
        _spool.Write(second, "run", 2, "1.seg.gz", TestSegments.Sealed("run", 2, 1, "second"));

        await _spool.Pass().WaitAsync(TimeSpan.FromSeconds(30));

        new[] { first.Folder, second.Folder }.Count(Directory.Exists).Should().Be(1);
        _spool.Service.Launches.Read().Items.Should().ContainSingle();
        _spool.Warnings.Should().Contain(x => x.StartsWith("Telemetry copy failed for"));
    }

    public void Dispose() => _spool.Dispose();

    private sealed class StallFirstInsert : ITelemetryIndex
    {
        private readonly TelemetryMemoryIndex _inner = new();
        private int _inserts;

        public bool Stall { get; set; }

        public Task<TelemetryEntry> Get(string runId, int producerId, int segNo, CancellationToken cancellationToken = default) =>
            _inner.Get(runId, producerId, segNo, cancellationToken);

        public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo, CancellationToken cancellationToken = default) =>
            _inner.GetLocal(runId, producerId, segNo, cancellationToken);

        public async Task<TelemetryInsertResult> Insert(TelemetryEntry entry, CancellationToken cancellationToken = default)
        {
            if (Stall && Interlocked.Increment(ref _inserts) == 1) await Task.Delay(Timeout.Infinite, cancellationToken);
            return await _inner.Insert(entry, cancellationToken);
        }

        public Task SaveToken(TelemetryToken token) => _inner.SaveToken(token);

        public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) => _inner.ValidToken(hash, runId, producerId, now);
    }
}
