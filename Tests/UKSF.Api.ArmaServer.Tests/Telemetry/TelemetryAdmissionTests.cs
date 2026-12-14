using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryAdmissionTests : IDisposable
{
    private static readonly byte[] Segment = TestSegments.Sealed("run", 1, 1, "row");
    private static readonly TrackedProcess Exited = new(4242, DateTime.UnixEpoch, "boot-a", 1);
    private readonly Mock<ITelemetryIndex> _index = new();
    private TelemetrySpool _spool = new();

    private TelemetryLaunchRecord RecordEnclosingTheArchive()
    {
        TestProcess.Sight();
        var record = _spool.Launch(Exited, _spool.Home);
        _spool.Write(record, "run", 1, "1.seg.gz", Segment);
        return record;
    }

    [Fact]
    public async Task UnreadableInventoryAtStartup_KeepsTelemetryDisabledAfterAccessIsRestored()
    {
        var record = RecordEnclosingTheArchive();
        var recordFile = Path.Combine(_spool.State, record.Id + ".json");
        var before = File.ReadAllText(recordFile);
        var restarted = _spool.Restarted();
        var startup = new TelemetryStartup(restarted) { RetryInterval = TimeSpan.FromMilliseconds(20) };

        using (new FileStream(recordFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await startup.StartAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        }

        await Task.Delay(300);
        var stored = await restarted.Store("run", 1, 1, TestSegments.Hash(Segment), new MemoryStream(Segment), CancellationToken.None);
        await TelemetryPendingCopy.Run(restarted, CancellationToken.None);
        await startup.StopAsync(CancellationToken.None);

        Directory.GetFiles(_spool.State).Should().Equal(recordFile);
        File.ReadAllText(recordFile).Should().Be(before);
        stored.Should().Be(("retry", (TelemetryReceipt)null));
        Directory.Exists(_spool.Archive).Should().BeFalse();
        (await _spool.Index.Get("run", 1, 1)).Should().BeNull();
        _spool.Logger.Verify(x => x.LogError(It.Is<string>(message => message.StartsWith("Telemetry is disabled")), It.IsAny<Exception>()), Times.Once);
    }

    [Fact]
    public async Task TokenRequestWhileDisabled_IsUnavailableAndWritesNothing()
    {
        _spool.Dispose();
        _spool = new TelemetrySpool(index: _index.Object);
        RecordEnclosingTheArchive();
        var restarted = _spool.Restarted();
        restarted.Start([]);
        var controller = new TelemetryController(restarted) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };

        var result = await controller.IssueToken("run", new TelemetryProducerRequest(1));

        result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        _index.Verify(x => x.SaveToken(It.IsAny<TelemetryToken>()), Times.Never);
    }

    public void Dispose() => _spool.Dispose();
}
