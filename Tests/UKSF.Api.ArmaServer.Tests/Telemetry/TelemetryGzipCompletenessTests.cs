using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryGzipCompletenessTests : IDisposable
{
    private readonly TelemetrySpool _spool = new();

    private Task<(string Status, TelemetryReceipt Receipt)> Put(byte[] body) =>
        _spool.Service.Store("run", 1, 2, TestSegments.Hash(body), new MemoryStream(body), CancellationToken.None);

    private TelemetryLaunchRecord ExitedLaunch()
    {
        TestProcess.Sight();
        return _spool.Launch(new TrackedProcess(4242, DateTime.UnixEpoch, "boot-a", 1));
    }

    [Fact]
    public async Task HashMatchingPutWithoutItsTrailer_GetsNoReceiptAndNoIndexRow()
    {
        var result = await Put(TestSegments.Sealed("run", 1, 2, "row")[..^8]);

        result.Should().Be(("badFormat", (TelemetryReceipt)null));
        (await _spool.Index.Get("run", 1, 2)).Should().BeNull();
    }

    [Fact]
    public async Task HashMatchingPutWithACorruptTrailer_GetsNoReceipt()
    {
        var body = TestSegments.Sealed("run", 1, 2, "row");
        body[^5] ^= 0xFF;

        var result = await Put(body);

        result.Should().Be(("badFormat", (TelemetryReceipt)null));
        (await _spool.Index.Get("run", 1, 2)).Should().BeNull();
    }

    [Fact]
    public async Task SealedSegmentCutMidMember_IsKeptAndLogged()
    {
        var launch = ExitedLaunch();
        var whole = TestSegments.SealedOfAtLeast("run", 1, 2, 200_000);
        var source = _spool.Write(launch, "run", 1, "2.seg.gz", whole[..(whole.Length / 2)]);

        await _spool.Pass();

        (await _spool.Index.Get("run", 1, 2)).Should().BeNull();
        File.Exists(source).Should().BeTrue();
        _spool.Service.Launches.Read().Items.Should().ContainSingle().Which.Ingested.Should().BeFalse();
        _spool.Warnings.Should().Contain(x => x.Contains(source));
    }

    [Fact]
    public async Task TruncatedSealedSibling_DoesNotSuppressItsOpen()
    {
        var launch = ExitedLaunch();
        var whole = TestSegments.SealedOfAtLeast("run", 1, 2, 200_000);
        var sealedPath = _spool.Write(launch, "run", 1, "2.seg.gz", whole[..(whole.Length / 2)]);
        var openPath = _spool.Write(launch, "run", 1, "2.open", Encoding.UTF8.GetBytes(TestSegments.Lines("run", 1, 2, "padded")));

        await _spool.Pass();

        File.Exists(openPath).Should().BeTrue();
        File.Exists(sealedPath).Should().BeTrue();
        (await _spool.Index.Get("run", 1, 2)).Should().BeNull();
        _spool.Warnings.Should().Contain(x => x.Contains(openPath) && x.Contains(sealedPath));
    }

    [Fact]
    public async Task CompleteSegment_RoundTripsThroughTheArchiveReader()
    {
        var launch = ExitedLaunch();
        var text = TestSegments.Lines("run", 1, 2, "kept");
        _spool.Write(launch, "run", 1, "2.seg.gz", TelemetrySegment.Seal(Encoding.UTF8.GetBytes(text)));

        await _spool.Pass();

        var entry = await _spool.Index.Get("run", 1, 2);
        TelemetrySegment.Validate(_spool.Archived(entry), CancellationToken.None).Should().Be(new SegmentIdentity("run", 1, 2));
        TestSegments.Unseal(_spool.Archived(entry)).Should().Be(text);
        Directory.Exists(launch.Folder).Should().BeFalse();
    }

    public void Dispose() => _spool.Dispose();
}
