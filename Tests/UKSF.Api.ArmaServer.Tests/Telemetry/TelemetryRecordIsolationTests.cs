using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryRecordIsolationTests : IDisposable
{
    private static readonly TrackedProcess First = new(4242, DateTime.UnixEpoch, "boot-a", 1);
    private static readonly TrackedProcess Second = new(4242, DateTime.UnixEpoch.AddSeconds(1), "boot-a", 2);
    private readonly TelemetrySpool _spool = new();

    private TelemetryLaunchRecord LaunchWith(TrackedProcess identity, int producer)
    {
        var launch = _spool.Launch(identity);
        _spool.Write(launch, "run", producer, "1.seg.gz", TestSegments.Sealed("run", producer, 1, "row"));
        return launch;
    }

    [Fact]
    public async Task UnknownThenGone_CopiesOnlyOnTheGonePass()
    {
        var launch = LaunchWith(First, 1);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Unreadable);
        await _spool.Pass();
        (await _spool.Index.Get("run", 1, 1)).Should().BeNull();

        TestProcess.Sight();
        await _spool.Pass();

        (await _spool.Index.Get("run", 1, 1)).Should().NotBeNull();
        Directory.Exists(launch.Folder).Should().BeFalse();
    }

    [Fact]
    public async Task TwoRecordsSharingAPid_ArchiveOnlyTheExitedIdentity()
    {
        var exited = LaunchWith(First, 1);
        var live = LaunchWith(Second, 2);
        TestProcess.Sight(Second);

        await _spool.Pass();

        (await _spool.Index.Get("run", 1, 1)).Should().NotBeNull();
        (await _spool.Index.Get("run", 2, 1)).Should().BeNull();
        Directory.Exists(exited.Folder).Should().BeFalse();
        Directory.Exists(live.Folder).Should().BeTrue();
    }

    [Fact]
    public async Task ThrowingProbeForOneRecord_DoesNotStopItsSibling()
    {
        LaunchWith(new TrackedProcess(4243, DateTime.UnixEpoch, "boot-a", 3), 1);
        LaunchWith(First, 2);
        OwnedProcesses.SightingReader.Value = processId => processId == 4243 ? throw new IOException("probe failed") : new ProcessSighting(ProcessSight.Absent);

        await _spool.Pass();

        (await _spool.Index.Get("run", 2, 1)).Should().NotBeNull();
        _spool.Warnings.Should().Contain(x => x.Contains("probe failed"));
    }

    public static TheoryData<string> Unusable =>
        new()
        {
            "null",
            """{"Id":"0bad","ServerId":"..","Slot":"dedi","LaunchId":"x","ProcessId":1,"StartedAt":"2026-01-01T00:00:00Z","SpoolRoot":"ROOT"}""",
            """{"Id":"0bad","ServerId":"srv","Slot":"..","LaunchId":"x","ProcessId":1,"StartedAt":"2026-01-01T00:00:00Z","SpoolRoot":"ROOT"}""",
            """{"Id":"0bad","ServerId":"srv","Slot":"dedi","LaunchId":"..","ProcessId":1,"StartedAt":"2026-01-01T00:00:00Z","SpoolRoot":"ROOT"}""",
            """{"Id":"0bad","ServerId":"srv","Slot":"dedi","LaunchId":"ABSOLUTE","ProcessId":1,"StartedAt":"2026-01-01T00:00:00Z","SpoolRoot":"ROOT"}"""
        };

    [Theory]
    [MemberData(nameof(Unusable))]
    public async Task UnusableRecord_IsRefusedAndItsSiblingIsStillArchived(string json)
    {
        var valid = LaunchWith(First, 1);
        var spool = JsonSerializer.Serialize(_spool.Spool)[1..^1];
        var absolute = JsonSerializer.Serialize(Path.GetFullPath(Path.Combine(_spool.Home, "elsewhere")))[1..^1];
        File.WriteAllText(Path.Combine(_spool.State, "0bad.json"), json.Replace("ROOT", spool).Replace("ABSOLUTE", absolute));
        var beside = Path.Combine(_spool.Home, "elsewhere");
        Directory.CreateDirectory(beside);
        TestProcess.Sight();

        await _spool.Pass();

        (await _spool.Index.Get("run", 1, 1)).Should().NotBeNull();
        Directory.Exists(valid.Folder).Should().BeTrue();
        Directory.Exists(beside).Should().BeTrue();
        _spool.Warnings.Should().Contain(x => x.Contains("0bad.json") && x.Contains("launch state is incomplete"));
    }

    public void Dispose() => _spool.Dispose();
}
