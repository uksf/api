using System;
using System.Collections.Concurrent;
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
public sealed class TelemetryRecoveryProgressTests : IDisposable
{
    private readonly TelemetrySpool _spool = new();
    private readonly TelemetryLaunchRecord _launch;
    private readonly ConcurrentDictionary<string, int> _reads = new();
    private readonly Func<string, CancellationToken, Task<byte[]>> _original = TelemetryCopy.ReadFile;
    private int _readsLeftInAttempt = int.MaxValue;

    public TelemetryRecoveryProgressTests()
    {
        TestProcess.Sight();
        _launch = _spool.Launch(new TrackedProcess(4242, DateTime.UnixEpoch, "boot-a", 1));
        TelemetryCopy.ReadFile = (path, cancellationToken) =>
        {
            if (Interlocked.Decrement(ref _readsLeftInAttempt) < 0) throw new OperationCanceledException("attempt budget spent");
            _reads.AddOrUpdate(path, 1, (_, count) => count + 1);
            return _original(path, cancellationToken);
        };
    }

    [Fact]
    public async Task LaunchLargerThanOneAttempt_FinishesLaterWithoutReadingCommittedSegmentsAgain()
    {
        for (var segNo = 1; segNo <= 3; segNo++) _spool.Write(_launch, "run", 1, $"{segNo}.seg.gz", TestSegments.Sealed("run", 1, segNo, "row" + segNo));
        TestProcess.Sight();

        _readsLeftInAttempt = 2;
        await _spool.Pass();
        var committedFirst = 0;
        for (var segNo = 1; segNo <= 3; segNo++)
            if (await _spool.Index.Get("run", 1, segNo) is not null)
                committedFirst++;
        _readsLeftInAttempt = int.MaxValue;
        await _spool.Pass();

        committedFirst.Should().Be(2);
        for (var segNo = 1; segNo <= 3; segNo++) (await _spool.Index.Get("run", 1, segNo)).Should().NotBeNull();
        _reads.Should().HaveCount(3);
        _reads.Values.Should().AllBeEquivalentTo(1);
        Directory.Exists(_launch.Folder).Should().BeFalse();
        _spool.Service.Launches.Read(CancellationToken.None).Items.Should().BeEmpty();
    }

    public void Dispose()
    {
        TelemetryCopy.ReadFile = _original;
        _spool.Dispose();
    }
}
