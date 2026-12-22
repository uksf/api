using System;
using System.IO;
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

public sealed class TelemetryGzipFramingTests : IDisposable
{
    private readonly TelemetrySpool _spool = new();

    public static TheoryData<string> Malformations => ["junk then trailer", "repeated trailer", "damaged header crc"];

    private static byte[] Malformed(string malformation, byte[] member)
    {
        var trailer = member[^8..];
        return malformation switch
        {
            "repeated trailer"   => [.. member, .. trailer],
            "damaged header crc" => TestSegments.WithHeaderCrc(member, true),
            _                    => [.. member, .. "junk"u8.ToArray(), .. trailer]
        };
    }

    private TelemetryLaunchRecord ExitedLaunch()
    {
        TestProcess.Sight();
        return _spool.Launch(new TrackedProcess(4242, DateTime.UnixEpoch, "boot-a", 1));
    }

    [Theory]
    [MemberData(nameof(Malformations))]
    public async Task HashMatchingPut_GetsNoReceiptAndNoIndexRow(string malformation)
    {
        var body = Malformed(malformation, TestSegments.Sealed("run", 1, 2, "row"));

        var result = await _spool.Service.Store("run", 1, 2, TestSegments.Hash(body), new MemoryStream(body), CancellationToken.None);

        result.Should().Be(("badFormat", (TelemetryReceipt)null));
        (await _spool.Index.Get("run", 1, 2)).Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(Malformations))]
    public async Task SealedRecoverySource_IsKeptAndLogged(string malformation)
    {
        var launch = ExitedLaunch();
        var source = _spool.Write(launch, "run", 1, "2.seg.gz", Malformed(malformation, TestSegments.Sealed("run", 1, 2, "row")));

        await _spool.Pass();

        (await _spool.Index.Get("run", 1, 2)).Should().BeNull();
        File.Exists(source).Should().BeTrue();
        _spool.Service.Launches.Read().Items.Should().ContainSingle().Which.Ingested.Should().BeFalse();
        _spool.Warnings.Should().Contain(x => x.Contains(source));
    }

    [Theory]
    [MemberData(nameof(Malformations))]
    public async Task SealedSibling_DoesNotSuppressItsOpen(string malformation)
    {
        var launch = ExitedLaunch();
        var text = TestSegments.Lines("run", 1, 2, "row");
        var sealedPath = _spool.Write(launch, "run", 1, "2.seg.gz", Malformed(malformation, TelemetrySegment.Seal(Encoding.UTF8.GetBytes(text))));
        var openPath = _spool.Write(launch, "run", 1, "2.open", Encoding.UTF8.GetBytes(text));

        await _spool.Pass();

        File.Exists(openPath).Should().BeTrue();
        File.Exists(sealedPath).Should().BeTrue();
        (await _spool.Index.Get("run", 1, 2)).Should().BeNull();
        _spool.Warnings.Should().Contain(x => x.Contains(openPath) && x.Contains(sealedPath));
    }

    [Fact]
    public void ValidMember_IsAccepted()
    {
        var path = Path.Combine(_spool.Home, "valid.seg.gz");
        File.WriteAllBytes(path, TestSegments.SealedOfAtLeast("run", 1, 2, 200_000));

        TelemetrySegment.Validate(path, CancellationToken.None).Should().Be(new SegmentIdentity("run", 1, 2));
    }

    [Fact]
    public async Task MemberWithAValidHeaderCrc_IsCommittedThroughPut()
    {
        var body = TestSegments.WithHeaderCrc(TestSegments.Sealed("run", 1, 2, "row"), false);

        var result = await _spool.Service.Store("run", 1, 2, TestSegments.Hash(body), new MemoryStream(body), CancellationToken.None);

        result.Status.Should().Be("committed");
        (await _spool.Index.Get("run", 1, 2)).Should().NotBeNull();
    }

    public void Dispose() => _spool.Dispose();
}
