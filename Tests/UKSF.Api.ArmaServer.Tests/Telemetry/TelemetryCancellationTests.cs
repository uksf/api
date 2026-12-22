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

public sealed class TelemetryCancellationTests : IDisposable
{
    private readonly TelemetrySpool _spool = new();

    [Fact]
    public async Task PassCancelledBeforeStateDiscovery_ReadsNoStateAndLeavesThePendingLaunch()
    {
        TestProcess.Sight();
        var launch = _spool.Launch(new TrackedProcess(4242, DateTime.UnixEpoch, "boot-a", 1));
        var source = _spool.Write(launch, "run", 1, "1.seg.gz", TestSegments.Sealed("run", 1, 1, "kept"));
        File.WriteAllText(Path.Combine(_spool.State, "0malformed.json"), "{");
        var recordFile = Path.Combine(_spool.State, launch.Id + ".json");
        var before = File.ReadAllText(recordFile);

        var pass = () => TelemetryPendingCopy.Run(_spool.Service, new CancellationToken(true));

        await pass.Should().ThrowAsync<OperationCanceledException>();
        _spool.Warnings.Should().BeEmpty();
        File.ReadAllText(recordFile).Should().Be(before);
        File.Exists(source).Should().BeTrue();
        (await _spool.Index.Get("run", 1, 1)).Should().BeNull();
    }

    [Fact]
    public void GzipValidationWithACancelledAttempt_StopsWithCancellation()
    {
        var path = Path.Combine(_spool.Home, "1.seg.gz");
        File.WriteAllBytes(path, TestSegments.SealedOfAtLeast("run", 1, 1, 1_000_000));

        var validate = () => TelemetrySegment.Validate(path, new CancellationToken(true));

        validate.Should().Throw<OperationCanceledException>();
        TelemetrySegment.Validate(path, CancellationToken.None).Should().Be(new SegmentIdentity("run", 1, 1));
    }

    public void Dispose() => _spool.Dispose();
}
