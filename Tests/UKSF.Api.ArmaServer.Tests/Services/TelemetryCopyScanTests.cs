using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryCopyScanTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task UnreadableProducer_Restored_LaterMonitorPassCopies()
    {
        var spool = Path.Combine(Path.GetTempPath(), "prod-deny-" + Path.GetRandomFileName());
        using var support = Open(spool);
        var sight = new ProcessSighting(ProcessSight.Present, TelemetryFixSupport.Started, "boot-s1", 10);
        OwnedProcesses.SightingReader.Value = _ => sight;
        var body = TelemetryFixSupport.Body("prod-deny");
        string producer = null;
        var passed = await support.Launch(
            "s1",
            Path.Combine(support.Home, "arma3server_x64.exe"),
            body,
            true,
            (root, args) =>
            {
                producer = TelemetryFixSupport.Producer(root, args);
                Deny(producer);
            }
        );
        var folder = TelemetryFixSupport.LaunchFolder(passed, support.LastArgs);
        sight = new ProcessSighting(ProcessSight.Absent);
        try
        {
            await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
            await Task.Delay(500);

            support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
            Directory.Exists(folder).Should().BeTrue();
            support.Archived(body).Should().BeFalse();
        }
        finally
        {
            Allow(producer);
        }

        await Wait(() => support.Archived(body) && support.Service.Launches.All().All(x => x.Copied), TimeSpan.FromSeconds(45));

        support.Archived(body).Should().BeTrue(string.Join(" | ", support.Logs));
        support.ReadArchive(body).Should().Be(body);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeTrue();
        Directory.Exists(folder).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnrecognizedDirectory_LeavesSegmentAndRecordPending(bool renameRun)
    {
        var spool = Path.Combine(Path.GetTempPath(), "scan-unknown-" + Path.GetRandomFileName());
        using var support = Open(spool);
        var sight = new ProcessSighting(ProcessSight.Present, TelemetryFixSupport.Started, "boot-s1", 10);
        OwnedProcesses.SightingReader.Value = _ => sight;
        var body = TelemetryFixSupport.Body("unknown");
        string renamed = null, segment = null;
        await support.Launch(
            "s1",
            Path.Combine(support.Home, "arma3server_x64.exe"),
            body,
            true,
            (root, args) =>
            {
                var producer = TelemetryFixSupport.Producer(root, args);
                var original = renameRun ? Directory.GetParent(producer)!.FullName : producer;
                renamed = original + " backup";
                Directory.Move(original, renamed);
                segment = renameRun ? Path.Combine(renamed, Path.GetFileName(producer), "seg.open") : Path.Combine(renamed, "seg.open");
            }
        );
        sight = new ProcessSighting(ProcessSight.Absent);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        File.Exists(segment).Should().BeTrue();
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
        support.Logs.Should().Contain(message => message.Contains(renamed, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task UnrecognizedEntry_LeavesSegmentAndRecordPending(int level)
    {
        var spool = Path.Combine(Path.GetTempPath(), "scan-extra-" + Path.GetRandomFileName());
        using var support = Open(spool);
        var sight = new ProcessSighting(ProcessSight.Present, TelemetryFixSupport.Started, "boot-s1", 10);
        OwnedProcesses.SightingReader.Value = _ => sight;
        var body = TelemetryFixSupport.Body("extra");
        string producer = null, extra = null;
        await support.Launch(
            "s1",
            Path.Combine(support.Home, "arma3server_x64.exe"),
            body,
            true,
            (root, args) =>
            {
                producer = TelemetryFixSupport.Producer(root, args);
                var run = Directory.GetParent(producer)!.FullName;
                var folder = TelemetryFixSupport.LaunchFolder(root, args);
                extra = Path.Combine(
                    level == 0 ? folder :
                    level == 1 ? run : producer,
                    "unexpected"
                );
                if (level == 3) Directory.CreateDirectory(extra);
                else File.WriteAllText(extra, "unrecognized");
            }
        );
        sight = new ProcessSighting(ProcessSight.Absent);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        File.Exists(Path.Combine(producer, "seg.open")).Should().BeTrue();
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
        support.Logs.Should().Contain(message => message.Contains(extra, StringComparison.OrdinalIgnoreCase));
    }

    [SymbolicLinkFact]
    public async Task LinkedOpen_IsNotReadCopiedOrDeleted() => await RefuseLinkedSegment(false);

    [SymbolicLinkFact]
    public async Task LinkedSealed_IsNotReadCopiedOrDeleted() => await RefuseLinkedSegment(true);

    private async Task RefuseLinkedSegment(bool sealedFile)
    {
        var spool = Path.Combine(Path.GetTempPath(), "seg-link-" + Path.GetRandomFileName());
        var outside = Path.Combine(Path.GetTempPath(), "seg-out-" + Path.GetRandomFileName());
        Directory.CreateDirectory(outside);
        using var support = Open(spool);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Present, TelemetryFixSupport.Started, "boot-s1", 10);
        var body = TelemetryFixSupport.Body(sealedFile ? "linked-sealed" : "linked-open");
        var payload = sealedFile ? Gzip(body) : System.Text.Encoding.UTF8.GetBytes(body);
        var target = Path.Combine(outside, sealedFile ? "seg.seg.gz" : "seg.open");
        File.WriteAllBytes(target, payload);
        string link = null;
        string folder = null;
        await support.Launch(
            "s1",
            Path.Combine(support.Home, "arma3server_x64.exe"),
            body,
            false,
            (root, args) =>
            {
                folder = TelemetryFixSupport.LaunchFolder(root, args);
                var producer = TelemetryFixSupport.Producer(root, args);
                Directory.CreateDirectory(producer);
                link = Path.Combine(producer, sealedFile ? "seg.seg.gz" : "seg.open");
                File.CreateSymbolicLink(link, target);
            }
        );
        var before = File.ReadAllBytes(target);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        try
        {
            await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
            await Task.Delay(500);

            support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
            Directory.Exists(folder).Should().BeTrue();
            File.Exists(link).Should().BeTrue();
            File.ReadAllBytes(target).Should().Equal(before);
            Stored(support, payload).Should().BeFalse();
            support.Archived(body).Should().BeFalse();
            support.Logs.Should().NotContain(message => message.Contains("read-error", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(outside)) Directory.Delete(outside, true);
        }
    }

    private static bool Stored(TelemetryFixSupport support, byte[] payload)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(payload));
        return File.Exists(Path.Combine(support.Store, hash));
    }

    private static byte[] Gzip(string body)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, true))
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(body);
            gzip.Write(bytes, 0, bytes.Length);
        }

        return output.ToArray();
    }

    private TelemetryFixSupport Open(string spool) => new(Parts(), spool, spool);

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
