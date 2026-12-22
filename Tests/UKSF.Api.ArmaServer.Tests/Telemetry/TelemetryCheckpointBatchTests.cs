using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

[Collection("telemetry-spool")]
public sealed class TelemetryCheckpointBatchTests : IDisposable
{
    private const int Segments = 130;

    private readonly TelemetrySpool _spool = new();
    private readonly TelemetryLaunchRecord _launch;
    private readonly Func<string, CancellationToken, Task<byte[]>> _original = TelemetryCopy.ReadFile;
    private readonly List<int> _checkpointedAtEachRead = [];
    private readonly List<int> _sourcesPresentAtEachRead = [];
    private readonly List<string> _sources = [];

    public TelemetryCheckpointBatchTests()
    {
        TestProcess.Sight();
        _launch = _spool.Launch(new TrackedProcess(4242, DateTime.UnixEpoch, "boot-a", 1));
        TelemetryCopy.ReadFile = (path, cancellationToken) =>
        {
            _checkpointedAtEachRead.Add(Checkpointed());
            _sourcesPresentAtEachRead.Add(_sources.Count(File.Exists));
            return _original(path, cancellationToken);
        };
    }

    private int Checkpointed() => _spool.Service.Launches.Read(CancellationToken.None).Items.Single(x => x.Id == _launch.Id).Committed.Count;

    [Fact]
    public async Task LaunchOf130Segments_ChecksProgressEvery64AndOnceForTheRemainder_AndKeepsSourcesUntilIngested()
    {
        for (var segNo = 1; segNo <= Segments; segNo++)
            _sources.Add(_spool.Write(_launch, "run", 1, $"{segNo}.seg.gz", TestSegments.Sealed("run", 1, segNo, "row" + segNo)));
        TestProcess.Sight();

        var complete = await TelemetryCopy.IngestLaunch(_spool.Service, _launch, _spool.Spool, _launch.Folder, _ => { }, CancellationToken.None);

        complete.Should().BeTrue();
        _checkpointedAtEachRead.Should().HaveCount(Segments);
        _checkpointedAtEachRead.Distinct().Should().Equal(0, 64, 128);
        _checkpointedAtEachRead.Count(x => x == 0).Should().Be(64);
        _checkpointedAtEachRead.Count(x => x == 64).Should().Be(64);
        Checkpointed().Should().Be(Segments);
        _sourcesPresentAtEachRead.Should().AllBeEquivalentTo(Segments);
        _sources.Should().OnlyContain(x => File.Exists(x));

        await _spool.Pass();

        _checkpointedAtEachRead.Should().HaveCount(Segments);
        for (var segNo = 1; segNo <= Segments; segNo++) (await _spool.Index.Get("run", 1, segNo)).Should().NotBeNull();
        Directory.Exists(_launch.Folder).Should().BeFalse();
        _spool.Service.Launches.Read(CancellationToken.None).Items.Should().BeEmpty();
    }

    public void Dispose()
    {
        TelemetryCopy.ReadFile = _original;
        _spool.Dispose();
    }
}
