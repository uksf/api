using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.Core.Processes;
using Xunit;
using Xunit.Abstractions;

namespace UKSF.Api.ArmaServer.Tests.Telemetry;

public sealed class TelemetryRootInventoryTests : IDisposable
{
    private static readonly byte[] Segment = TestSegments.Sealed("run", 1, 1, "row");
    private readonly TelemetrySpool _spool = new();
    private readonly Mock<IProcessUtilities> _processes = new();
    private string _arguments;

    public TelemetryRootInventoryTests(ITestOutputHelper output)
    {
        _spool.Logger.Setup(x => x.LogError(It.IsAny<string>(), It.IsAny<Exception>()))
              .Callback<string, Exception>((message, exception) => output.WriteLine($"{message}{Environment.NewLine}{exception}"));
        _spool.Logger.Setup(x => x.LogError(It.IsAny<Exception>())).Callback<Exception>(exception => output.WriteLine(exception.ToString()));
        _processes.Setup(x => x.LaunchManagedProcess(
                             It.IsAny<string>(),
                             It.IsAny<string>(),
                             It.IsAny<ProcessPriorityClass>(),
                             It.IsAny<IReadOnlyDictionary<string, string>>()
                         )
                  )
                  .Callback<string, string, ProcessPriorityClass, IReadOnlyDictionary<string, string>>((_, arguments, _, _) => _arguments = arguments)
                  .Returns(7777);
    }

    public static TheoryData<string> OverlappingRecordedSpools => new() { "archive", "state" };

    [Theory]
    [MemberData(nameof(OverlappingRecordedSpools))]
    public async Task RecordedSpoolEnclosingTheArchiveOrState_DisablesTelemetryAtStartupAndTheApiCarriesOn(string enclosed)
    {
        TestProcess.Sight();
        var enclosing = Path.GetDirectoryName(enclosed == "archive" ? _spool.Archive : _spool.State)!;
        var record = _spool.Launch(new TrackedProcess(4242, DateTime.UnixEpoch, "boot-a", 1), enclosing);
        var recordFile = Path.Combine(_spool.State, record.Id + ".json");
        var before = File.ReadAllText(recordFile);
        var restarted = _spool.Restarted();
        var startup = new TelemetryStartup(restarted);

        await startup.StartAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        var stored = await restarted.Store("run", 1, 1, TestSegments.Hash(Segment), new MemoryStream(Segment), CancellationToken.None);
        var launch = restarted.Begin("srv", Path.Combine(_spool.Home, "arma3server_x64"));
        launch.Start(_processes.Object, "arma3server_x64", "-port=2302", ProcessPriorityClass.Normal, "dedi");
        await TelemetryPendingCopy.Run(restarted, CancellationToken.None);
        await startup.StopAsync(CancellationToken.None);

        stored.Should().Be(("retry", (TelemetryReceipt)null));
        _arguments.Should().Be("-port=2302");
        File.ReadAllText(recordFile).Should().Be(before);
        Directory.Exists(_spool.Archive).Should().BeFalse();
        _spool.Logger.Verify(x => x.LogError(It.Is<string>(message => message.StartsWith("Telemetry is disabled")), It.IsAny<Exception>()), Times.Once);
    }

    [Fact]
    public async Task RecordedSpoolsThatOverlapNothing_LeaveTelemetryEnabled()
    {
        TestProcess.Sight();
        _spool.Launch(new TrackedProcess(4242, DateTime.UnixEpoch, "boot-a", 1));
        var restarted = _spool.Restarted();
        var startup = new TelemetryStartup(restarted);

        try
        {
            await startup.StartAsync(CancellationToken.None);
            var stored = await restarted.Store("run", 1, 1, TestSegments.Hash(Segment), new MemoryStream(Segment), CancellationToken.None);

            stored.Status.Should().Be("committed");
            restarted.Enabled.Should().BeTrue();
        }
        finally
        {
            await startup.StopAsync(CancellationToken.None);
        }
    }

    public void Dispose() => _spool.Dispose();
}
