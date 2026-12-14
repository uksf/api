using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryExitCopyTests : IDisposable
{
    private static readonly TrackedProcess Dedicated = new(4242, new DateTime(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc), "boot-a", 900);
    private readonly TelemetrySpool _spool = new();

    [Fact]
    public async Task ExitedTornOpen_ArchivesItsCompleteLinesAsAGzipSegment()
    {
        TestProcess.Sight();
        var launch = _spool.Launch(Dedicated);
        var complete = TestSegments.Lines("run", 1, 2, "kept");
        _spool.Write(launch, "run", 1, "2.open", Encoding.UTF8.GetBytes(complete + "S\ttorn"));

        await _spool.Pass();

        var entry = await _spool.Index.Get("run", 1, 2);
        entry.Should().NotBeNull();
        TelemetrySegment.Validate(_spool.Archived(entry), CancellationToken.None).Should().Be(new SegmentIdentity("run", 1, 2));
        TestSegments.Unseal(_spool.Archived(entry)).Should().Be(complete);
        Directory.Exists(launch.Folder).Should().BeFalse();
        _spool.Service.Launches.Read().Items.Should().BeEmpty();
    }

    [Fact]
    public async Task SegmentWhoseHeaderNamesAnotherPlace_StaysAndWritesNoRow()
    {
        TestProcess.Sight();
        var launch = _spool.Launch(Dedicated);
        var source = _spool.Write(launch, "run", 1, "2.seg.gz", TestSegments.Sealed("run", 1, 3, "misplaced"));

        await _spool.Pass();

        (await _spool.Index.Get("run", 1, 2)).Should().BeNull();
        (await _spool.Index.Get("run", 1, 3)).Should().BeNull();
        File.Exists(source).Should().BeTrue();
        _spool.Service.Launches.Read().Items.Should().ContainSingle();
    }

    [Fact]
    public async Task LiveLaunch_CopiesNothingAndKeepsItsSpool()
    {
        TestProcess.Sight(Dedicated);
        var launch = _spool.Launch(Dedicated);
        var source = _spool.Write(launch, "run", 1, "1.seg.gz", TestSegments.Sealed("run", 1, 1, "live"));

        await _spool.Pass();

        (await _spool.Index.Get("run", 1, 1)).Should().BeNull();
        File.Exists(source).Should().BeTrue();
        _spool.Service.Launches.Read().Items.Should().ContainSingle().Which.ExitSeenAt.Should().BeNull();
    }

    [Fact]
    public async Task ReusedPid_CountsAsExitedAndCopies()
    {
        TestProcess.Sight(Dedicated with { StartTicks = 901 });
        var launch = _spool.Launch(Dedicated);
        _spool.Write(launch, "run", 1, "1.seg.gz", TestSegments.Sealed("run", 1, 1, "done"));

        await _spool.Pass();

        (await _spool.Index.Get("run", 1, 1)).Should().NotBeNull();
        Directory.Exists(launch.Folder).Should().BeFalse();
    }

    [Fact]
    public async Task UnreadableIdentity_CopiesNothingAndKeepsItsSpool()
    {
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Unreadable);
        var launch = _spool.Launch(Dedicated);
        var source = _spool.Write(launch, "run", 1, "1.seg.gz", TestSegments.Sealed("run", 1, 1, "unknown"));

        await _spool.Pass();

        (await _spool.Index.Get("run", 1, 1)).Should().BeNull();
        File.Exists(source).Should().BeTrue();
    }

    [Fact]
    public async Task SecondPassAfterCopy_AddsNoSecondObject()
    {
        TestProcess.Sight();
        var launch = _spool.Launch(Dedicated);
        _spool.Write(launch, "run", 1, "1.seg.gz", TestSegments.Sealed("run", 1, 1, "once"));

        await _spool.Pass();
        await _spool.Pass();

        Directory.GetFiles(_spool.Archive).Should().ContainSingle();
    }

    [Fact]
    public async Task RecordedSpool_IsCopiedAfterTheConfiguredRootChanges()
    {
        using var moved = new TelemetrySpool(Path.Combine(Path.GetTempPath(), "telemetry-spool-tests", Guid.NewGuid().ToString("N"), "today"));
        TestProcess.Sight();
        var launch = moved.Launch(Dedicated, moved.Spool);
        moved.Write(launch, "run", 1, "1.seg.gz", TestSegments.Sealed("run", 1, 1, "recorded"));

        await moved.Pass();

        (await moved.Index.Get("run", 1, 1)).Should().NotBeNull();
        Directory.Exists(launch.Folder).Should().BeFalse();
    }

    public void Dispose() => _spool.Dispose();
}
