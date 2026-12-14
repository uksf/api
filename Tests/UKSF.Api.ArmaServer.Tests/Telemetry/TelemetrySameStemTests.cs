using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetrySameStemTests : IDisposable
{
    private const string Header = "H\trun\t1\tdedi\t2\t1710000000000\t0\t0\n";
    private readonly TelemetrySpool _spool = new();
    private readonly TelemetryLaunchRecord _launch;

    public TelemetrySameStemTests() => _launch = _spool.Launch(new TrackedProcess(4242, DateTime.UnixEpoch, "boot-a", 1));

    private Task Pass()
    {
        TestProcess.Sight();
        return _spool.Pass();
    }

    private string Sealed(string text) => _spool.Write(_launch, "run", 1, "2.seg.gz", TelemetrySegment.Seal(Encoding.UTF8.GetBytes(text)));

    private string Open(string text, string name = "2.open") => _spool.Write(_launch, "run", 1, name, Encoding.UTF8.GetBytes(text));

    [Theory]
    [InlineData(Header + "S\ta\nS\tb\n", Header + "S\ta\nS\tb\n")]
    [InlineData(Header + "S\ta\nS\tb\n", Header + "S\ta\n")]
    [InlineData(Header + "S\ta\nS\tb\n", Header + "S\ta\nS\tb")]
    public async Task OpenWhoseCompleteLinesTheSealedSegmentAlreadyHolds_IsSuppressed(string sealedText, string openText)
    {
        Sealed(sealedText);
        Open(openText);

        await Pass();

        var entry = await _spool.Index.Get("run", 1, 2);
        TestSegments.Unseal(_spool.Archived(entry)).Should().Be(sealedText);
        Directory.Exists(_launch.Folder).Should().BeFalse();
        _spool.Service.Launches.Read().Items.Should().BeEmpty();
    }

    [Theory]
    [InlineData(Header + "S\ta\n", Header + "S\ta\nS\textra\n")]
    [InlineData(Header + "S\ta\n", "H\tother\t1\tdedi\t2\t1710000000000\t0\t0\nS\ta\n")]
    public async Task OpenHoldingRowsTheSealedSegmentLacks_KeepsTheLaunchPendingAndNamesBothFiles(string sealedText, string openText)
    {
        var sealedPath = Sealed(sealedText);
        var openPath = Open(openText);

        await Pass();

        TestSegments.Unseal(_spool.Archived(await _spool.Index.Get("run", 1, 2))).Should().Be(sealedText);
        File.ReadAllText(openPath).Should().Be(openText);
        _spool.Service.Launches.Read().Items.Should().ContainSingle().Which.Ingested.Should().BeFalse();
        _spool.Warnings.Should().Contain(x => x.Contains(openPath) && x.Contains(sealedPath));
    }

    [Fact]
    public async Task OpenWhoseStemDiffersOnlyByCase_IsNotSuppressedBySealedSibling()
    {
        _spool.Write(_launch, "run", 1, "a.seg.gz", TelemetrySegment.Seal(Encoding.UTF8.GetBytes(Header)));
        var openPath = Open(Header + "S\tonly-here\n", "A.open");

        await Pass();

        File.Exists(openPath).Should().BeTrue();
        _spool.Warnings.Should().Contain(x => x.Contains(openPath) && x.Contains("does not match its place"));
    }

    public void Dispose() => _spool.Dispose();
}
