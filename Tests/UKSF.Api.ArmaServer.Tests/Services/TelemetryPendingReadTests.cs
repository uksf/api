using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryPendingReadTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task InaccessibleStateDirectory_RetriesAndArchivesWithoutANewLaunch()
    {
        using var support = Open(Path.Combine(Path.GetTempPath(), "state-deny-" + Path.GetRandomFileName()));
        var body = TelemetryFixSupport.Body("state-deny");
        Note(support, body, "launch1");
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        Deny(support.State);
        try
        {
            await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
            await Task.Delay(500);
        }
        finally
        {
            Allow(support.State);
        }

        await Wait(() => support.Archived(body) && support.Service.Launches.All().All(x => x.Copied), TimeSpan.FromSeconds(45));

        support.ReadArchive(body).Should().Be(body);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeTrue();
        LaunchCount().Should().Be(0);
    }

    [Fact]
    public async Task LockedSoleRecord_RetriesAndArchivesWithoutANewLaunch()
    {
        using var support = Open(Path.Combine(Path.GetTempPath(), "state-lock-" + Path.GetRandomFileName()));
        var body = TelemetryFixSupport.Body("state-lock");
        Note(support, body, "launch1");
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        var record = Directory.GetFiles(support.State, "*.json").Should().ContainSingle().Subject;
        await using (var locked = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            _ = locked.Length;
            await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
            await Task.Delay(500);
        }

        await Wait(() => support.Archived(body) && support.Service.Launches.All().All(x => x.Copied), TimeSpan.FromSeconds(45));

        support.ReadArchive(body).Should().Be(body);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeTrue();
        LaunchCount().Should().Be(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InaccessibleFirstRecord_DoesNotBlockOtherLaunch(bool locked)
    {
        using var support = Open(Path.Combine(Path.GetTempPath(), "state-multi-" + Path.GetRandomFileName()));
        var first = TelemetryFixSupport.Body("multi-first");
        var second = TelemetryFixSupport.Body("multi-second").Replace("run-1", "run-2");
        Note(support, first, "launch1");
        Note(support, second, "launch2");
        var record = Directory.GetFiles(support.State, "*.json")[0];
        var launch = System.Text.Json.JsonSerializer.Deserialize<UKSF.Api.ArmaServer.Telemetry.TelemetryLaunchRecord>(File.ReadAllText(record))!.LaunchId;
        var inaccessibleBody = launch == "launch1" ? first : second;
        var accessibleBody = launch == "launch1" ? second : first;
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        FileStream handle = null;
        try
        {
            if (locked) handle = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.None);
            else DenyFile(record);
            await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
            await Wait(() => support.Archived(accessibleBody), TimeSpan.FromSeconds(5));
            support.ReadArchive(accessibleBody).Should().Be(accessibleBody);
            support.Archived(inaccessibleBody).Should().BeFalse();
        }
        finally
        {
            handle?.Dispose();
            if (!locked) AllowFile(record);
        }

        await Wait(() => support.Archived(inaccessibleBody), TimeSpan.FromSeconds(45));
        support.ReadArchive(inaccessibleBody).Should().Be(inaccessibleBody);
    }

    private static void DenyFile(string path)
    {
        if (OperatingSystem.IsWindows()) Run("icacls", $"\"{path}\" /deny *S-1-1-0:(R)");
        else File.SetUnixFileMode(path, UnixFileMode.None);
    }

    private static void AllowFile(string path)
    {
        if (OperatingSystem.IsWindows()) Run("icacls", $"\"{path}\" /remove:d *S-1-1-0");
        else File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private int LaunchCount()
    {
        var count = 0;
        _mockProcessUtilities.Verify(
            x => x.LaunchManagedProcess(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<ProcessPriorityClass>(),
                It.IsAny<IReadOnlyDictionary<string, string>>()
            ),
            Times.Exactly(count)
        );
        return count;
    }

    private static void Note(TelemetryFixSupport support, string body, string launch)
    {
        var run = body.Contains("run-2") ? "run-2" : "run-1";
        var dir = Path.Combine(support.Spool, "s1", "dedi", launch, run, "7");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "seg.open"), body);
        support.Service.Launches.Save(
            new UKSF.Api.ArmaServer.Telemetry.TelemetryLaunchRecord
            {
                ServerId = "s1",
                Slot = "dedi",
                LaunchId = launch,
                ProcessId = 4242,
                StartedAt = TelemetryFixSupport.Started,
                BootId = "boot-a",
                StartTicks = 10,
                SpoolRoot = support.Spool
            }
        );
    }

    private TelemetryFixSupport Open(string spool) => new(Parts(), spool, null);

    private TelemetryFixParts Parts() =>
        new()
        {
            Context = _mockContext,
            Servers = _servers,
            Helpers = _mockHelpers,
            Process = _mockProcessUtilities,
            Http = _mockHttpClientFactory,
            Hub = _mockServersHub,
            Missions = _mockMissionsService,
            Rpt = _mockRptLogService,
            Stats = _mockMissionStatsService,
            Capture = _mockOpSessionCaptureService,
            Variables = _mockVariablesService,
            Logger = _mockLogger
        };

    private static async Task Wait(Func<bool> done, TimeSpan limit)
    {
        var until = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < until)
        {
            if (done()) return;
            await Task.Delay(100);
        }
    }

    private static void Deny(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Run("icacls", $"\"{path}\" /deny *S-1-1-0:(OI)(CI)(F)");
            return;
        }

        File.SetUnixFileMode(path, UnixFileMode.None);
    }

    private static void Allow(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Run("icacls", $"\"{path}\" /remove:d *S-1-1-0 /T");
            return;
        }

        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void Run(string file, string args)
    {
        using var process = Process.Start(
            new ProcessStartInfo(file, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            }
        );
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException(file + " failed for " + args);
    }
}
