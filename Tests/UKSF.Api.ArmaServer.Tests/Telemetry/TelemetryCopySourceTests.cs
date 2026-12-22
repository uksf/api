using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryCopySourceTests : IDisposable
{
    private static readonly TrackedProcess Dedicated = new(4242, DateTime.UnixEpoch, "boot-a", 1);
    private readonly TelemetrySpool _spool = new();
    private readonly TelemetryLaunchRecord _launch;
    private readonly string _segment;

    public TelemetryCopySourceTests()
    {
        _launch = _spool.Launch(Dedicated);
        _segment = _spool.Write(_launch, "run", 1, "1.seg.gz", TestSegments.Sealed("run", 1, 1, "row"));
    }

    private Task Pass()
    {
        TestProcess.Sight();
        return _spool.Pass();
    }

    [Fact]
    public async Task UnrecognizedEntryAndDirectory_KeepTheLaunchPendingAndAreNamed()
    {
        var entry = _spool.Write(_launch, "run", 1, "notes.txt", [1]);
        var directory = Path.Combine(_launch.Folder, "not a run");
        Directory.CreateDirectory(directory);

        await Pass();

        (await _spool.Index.Get("run", 1, 1)).Should().NotBeNull();
        File.Exists(entry).Should().BeTrue();
        _spool.Warnings.Should().Contain(x => x.Contains("unrecognized " + entry)).And.Contain(x => x.Contains("unrecognized " + directory));
        _spool.Service.Launches.Read().Items.Should().ContainSingle().Which.Ingested.Should().BeFalse();
    }

    [Fact]
    public async Task ConflictingArchivedSegment_KeepsTheSourceAndNamesIt()
    {
        var other = TestSegments.Sealed("run", 1, 1, "other");
        await _spool.Service.Store("run", 1, 1, TestSegments.Hash(other), new MemoryStream(other), CancellationToken.None);

        await Pass();

        File.Exists(_segment).Should().BeTrue();
        _spool.Warnings.Should().Contain("conflict " + _segment);
    }

    [Theory]
    [InlineData("run", 2)]
    [InlineData("other", 1)]
    public async Task SegmentWhoseHeaderNamesAnotherRunOrProducer_StaysAndWritesNoRow(string run, int producer)
    {
        var misplaced = _spool.Write(_launch, "run", 1, "2.seg.gz", TestSegments.Sealed(run, producer, 2, "misplaced"));

        await Pass();

        (await _spool.Index.Get(run, producer, 2)).Should().BeNull();
        File.Exists(misplaced).Should().BeTrue();
        _spool.Warnings.Should().Contain(x => x.Contains("does not match its place " + misplaced));
    }

    [Fact]
    public async Task ExpiredButCopyableLaunch_IsArchivedRatherThanExpired()
    {
        _launch.ExitSeenAt = _spool.Clock.Now.UtcDateTime.AddDays(-10);
        _spool.Service.Launches.Save(_launch);

        await Pass();

        (await _spool.Index.Get("run", 1, 1)).Should().NotBeNull();
        _spool.Warnings.Should().NotContain(x => x.Contains("was not copied"));
    }

    [Fact]
    public async Task ExpiredStillLiveLaunch_IsKept()
    {
        _spool.Clock.Now = _spool.Clock.Now.AddDays(30);
        TestProcess.Sight(Dedicated);

        await _spool.Pass();

        File.Exists(_segment).Should().BeTrue();
        _spool.Service.Launches.Read().Items.Should().ContainSingle().Which.ExitSeenAt.Should().BeNull();
    }

    [Fact]
    public async Task BlockedRemovalAfterCopy_ResumesFromTheCheckpointWithoutStoringAgain()
    {
        var blocker = Path.Combine(_spool.State, "0blocker.json");
        File.WriteAllText(blocker, "{}");
        await Pass();
        Directory.Exists(_launch.Folder).Should().BeTrue();
        File.Delete(blocker);
        var archived = Directory.GetFiles(_spool.Archive);
        File.Delete(archived[0]);

        await Pass();

        Directory.Exists(_launch.Folder).Should().BeFalse();
        _spool.Service.Launches.Read().Items.Should().BeEmpty();
        Directory.GetFiles(_spool.Archive).Should().BeEmpty();
    }

    public void Dispose() => _spool.Dispose();
}
