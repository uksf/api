using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

[Collection("telemetry-spool")]
public sealed class TelemetryCopyReadTests : IDisposable
{
    private readonly TelemetrySpool _spool = new();
    private readonly TelemetryLaunchRecord _launch;
    private readonly ConcurrentDictionary<string, int> _reads = new();
    private readonly Func<string, CancellationToken, Task<byte[]>> _original = TelemetryCopy.ReadFile;

    public TelemetryCopyReadTests()
    {
        TestProcess.Sight();
        _launch = _spool.Launch(new TrackedProcess(4242, DateTime.UnixEpoch, "boot-a", 1));
        TelemetryCopy.ReadFile = async (path, cancellationToken) =>
        {
            _reads.AddOrUpdate(path, 1, (_, count) => count + 1);
            var bytes = await _original(path, cancellationToken);
            await File.WriteAllBytesAsync(path, new byte[bytes.Length], cancellationToken);
            return bytes;
        };
    }

    private async Task<string> Pass(byte[] segment)
    {
        var path = _spool.Write(_launch, "run", 1, "2.seg.gz", segment);
        TestProcess.Sight();
        await _spool.Pass();
        return path;
    }

    [Fact]
    public async Task ValidSealedSegment_IsStoredFromItsOneRead()
    {
        var segment = TestSegments.Sealed("run", 1, 2, "row");

        var path = await Pass(segment);

        var entry = await _spool.Index.Get("run", 1, 2);
        entry.Should().NotBeNull();
        File.ReadAllBytes(_spool.Archived(entry)).Should().Equal(segment);
        _reads[path].Should().Be(1);
    }

    [Fact]
    public async Task SealedSegmentWithACorruptCrc_IsRefusedAndKept()
    {
        var segment = TestSegments.Sealed("run", 1, 2, "row");
        segment[^8] ^= 0xFF;

        var path = await Pass(segment);

        (await _spool.Index.Get("run", 1, 2)).Should().BeNull();
        File.Exists(path).Should().BeTrue();
        _spool.Warnings.Should().Contain("incomplete, unreadable or oversized segment " + path);
        _reads[path].Should().Be(1);
    }

    [Fact]
    public async Task SealedSegmentNamingAnotherRun_IsRefusedAndKept()
    {
        var path = await Pass(TestSegments.Sealed("other", 1, 2, "row"));

        (await _spool.Index.Get("other", 1, 2)).Should().BeNull();
        File.Exists(path).Should().BeTrue();
        _spool.Warnings.Should().Contain("identity other/1/2 does not match its place " + path);
    }

    [Fact]
    public async Task SealedSegmentWithoutAnHLine_IsRefusedAndKept()
    {
        var path = await Pass(TelemetrySegment.Seal("S\trow\n"u8.ToArray()));

        (await _spool.Index.Get("run", 1, 2)).Should().BeNull();
        File.Exists(path).Should().BeTrue();
        _spool.Warnings.Should().Contain("incomplete, unreadable or oversized segment " + path);
    }

    public void Dispose()
    {
        TelemetryCopy.ReadFile = _original;
        _spool.Dispose();
    }
}
