using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryCopyBoundaryTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task LinkedLaunchFolder_IsNotRead() => await RefuseLink(LinkKind.Launch);

    [Fact]
    public async Task LinkedAncestor_IsNotRead() => await RefuseLink(LinkKind.Ancestor);

    [Fact]
    public async Task LinkedChild_IsNotRead() => await RefuseLink(LinkKind.Child);

    [Fact]
    public async Task LateArchiveAlias_WritesNothingIntoTheSpool()
    {
        var spool = Path.Combine(Path.GetTempPath(), "alias-spool-" + Path.GetRandomFileName());
        using var support = Open(spool, spool);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Present, TelemetryFixSupport.Started, "boot-s1", 10);
        var body = TelemetryFixSupport.Body("alias");
        var passed = await support.Launch("s1", Path.Combine(support.Home, "arma3server_x64.exe"), body, true);
        var before = File.ReadAllBytes(Segment(passed, support.LastArgs));
        var alias = Path.Combine(spool, "alias-target");
        Directory.CreateDirectory(alias);
        if (Directory.Exists(support.Store)) Directory.Delete(support.Store, true);
        Link(support.Store, alias);

        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        support.Archived(body).Should().BeFalse();
        Directory.EnumerateFiles(spool, "*", SearchOption.AllDirectories).Should().NotContain(path => Path.GetFileName(path) == TelemetryFixSupport.Hash(body));
        File.ReadAllBytes(Segment(passed, support.LastArgs)).Should().Equal(before);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
    }

    [Fact]
    public async Task MissingLaunchFolder_IsCopiedAndLogged()
    {
        var spool = Path.Combine(Path.GetTempPath(), "miss-" + Path.GetRandomFileName());
        using var support = Open(spool, spool);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        var passed = await support.Launch("s1", Path.Combine(support.Home, "arma3server_x64.exe"), TelemetryFixSupport.Body("missing"), false);
        var folder = TelemetryFixSupport.LaunchFolder(passed, support.LastArgs);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeTrue();
        support.Logs.Should()
               .Contain(message => message.Contains("missing", StringComparison.OrdinalIgnoreCase) &&
                                   message.Contains(folder, StringComparison.OrdinalIgnoreCase)
               );
    }

    [Fact]
    public async Task UnreadableLaunchFolder_Retries()
    {
        var spool = Path.Combine(Path.GetTempPath(), "unread-" + Path.GetRandomFileName());
        using var support = Open(spool, spool);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Present, TelemetryFixSupport.Started, "boot-s1", 10);
        var passed = await support.Launch("s1", Path.Combine(support.Home, "arma3server_x64.exe"), TelemetryFixSupport.Body("unread"), false);
        var folder = TelemetryFixSupport.LaunchFolder(passed, support.LastArgs);
        Directory.CreateDirectory(folder);
        Deny(folder);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
        support.Logs.Should()
               .Contain(message => message.Contains("unreadable", StringComparison.OrdinalIgnoreCase) &&
                                   message.Contains(folder, StringComparison.OrdinalIgnoreCase)
               );
        Allow(folder);
    }

    [Fact]
    public async Task Retry_LogsTheFileAndKeepsTheFolder() => await OutcomeKeepsFolder(new FixedOutcomeIndex("retry"), "retry");

    [Fact]
    public async Task Conflict_LogsTheFileAndKeepsTheFolder() => await OutcomeKeepsFolder(new FixedOutcomeIndex("conflict"), "conflict");

    [Fact]
    public async Task ReadError_KeepsTheFolder()
    {
        var spool = Path.Combine(Path.GetTempPath(), "readerr-" + Path.GetRandomFileName());
        using var support = Open(spool, spool);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Present, TelemetryFixSupport.Started, "boot-s1", 10);
        var body = TelemetryFixSupport.Body("locked");
        var passed = await support.Launch("s1", Path.Combine(support.Home, "arma3server_x64.exe"), body, true);
        var file = Segment(passed, support.LastArgs);
        await using var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
        Directory.Exists(TelemetryFixSupport.LaunchFolder(passed, support.LastArgs)).Should().BeTrue();
        support.Logs.Should().Contain(message => message.Contains(file, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Copied_DeletesTheLaunchFolder()
    {
        var spool = Path.Combine(Path.GetTempPath(), "del-" + Path.GetRandomFileName());
        using var support = Open(spool, spool);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        var body = TelemetryFixSupport.Body("delete");
        var passed = await support.Launch("s1", Path.Combine(support.Home, "arma3server_x64.exe"), body, true);
        var folder = TelemetryFixSupport.LaunchFolder(passed, support.LastArgs);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        support.ReadArchive(body).Should().Be(body);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeTrue();
        Directory.Exists(folder).Should().BeFalse();
    }

    private async Task OutcomeKeepsFolder(ITelemetryIndex index, string outcome)
    {
        var spool = Path.Combine(Path.GetTempPath(), outcome + "-" + Path.GetRandomFileName());
        using var support = Open(spool, spool, index);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);
        var body = TelemetryFixSupport.Body(outcome);
        var passed = await support.Launch("s1", Path.Combine(support.Home, "arma3server_x64.exe"), body, true);
        var file = Segment(passed, support.LastArgs);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
        Directory.Exists(TelemetryFixSupport.LaunchFolder(passed, support.LastArgs)).Should().BeTrue();
        File.Exists(file).Should().BeTrue();
        support.Logs.Should()
               .Contain(message => message.Contains(outcome, StringComparison.OrdinalIgnoreCase) && message.Contains(file, StringComparison.OrdinalIgnoreCase));
    }

    private async Task RefuseLink(LinkKind kind)
    {
        var spool = Path.Combine(Path.GetTempPath(), "link-" + Path.GetRandomFileName());
        var outside = Path.Combine(Path.GetTempPath(), "outside-" + Path.GetRandomFileName());
        using var support = Open(spool, spool);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Present, TelemetryFixSupport.Started, "boot-s1", 10);
        var body = TelemetryFixSupport.Body("escaped-" + kind);
        var passed = await support.Launch("s1", Path.Combine(support.Home, "arma3server_x64.exe"), body, false);
        var launch = TelemetryFixSupport.LaunchFolder(passed, support.LastArgs);
        var outsideFile = Plant(kind, spool, launch, outside, body);
        var before = File.ReadAllBytes(outsideFile);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        support.Archived(body).Should().BeFalse();
        File.ReadAllBytes(outsideFile).Should().Equal(before);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
        if (Directory.Exists(outside)) Directory.Delete(outside, true);
    }

    private static string Plant(LinkKind kind, string spool, string launch, string outside, string body)
    {
        var outsideProducer = Path.Combine(outside, "run-1", "7");
        Directory.CreateDirectory(outsideProducer);
        var file = Path.Combine(outsideProducer, "seg.open");
        File.WriteAllText(file, body);
        Directory.CreateDirectory(spool);
        if (kind == LinkKind.Ancestor)
        {
            Link(Path.Combine(spool, "v3"), outside);
            return file;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(launch)!);
        if (kind == LinkKind.Launch)
        {
            Link(launch, outside);
            return file;
        }

        Directory.CreateDirectory(launch);
        Link(Path.Combine(launch, "run-1"), Path.Combine(outside, "run-1"));
        return file;
    }

    private static string Segment(string root, string args) => Path.Combine(TelemetryFixSupport.Producer(root, args), "seg.open");

    private TelemetryFixSupport Open(string config, string env, ITelemetryIndex index = null) => new(Parts(), config, env, index);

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

    private static void Link(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            using var process = Process.Start(
                new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            );
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException(process.StandardError.ReadToEnd() + process.StandardOutput.ReadToEnd());
            return;
        }

        Directory.CreateSymbolicLink(link, target);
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
            Run("icacls", $"\"{path}\" /grant *S-1-1-0:(OI)(CI)(F)");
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
    }

    private enum LinkKind
    {
        Launch,
        Ancestor,
        Child
    }

    private sealed class FixedOutcomeIndex(string outcome) : ITelemetryIndex
    {
        public Task<TelemetryEntry> Get(string runId, int producerId, int segNo) =>
            Task.FromResult(
                outcome == "conflict"
                    ? new TelemetryEntry
                    {
                        RunId = runId,
                        ProducerId = producerId,
                        SegNo = segNo,
                        Sha256 = "other"
                    }
                    : null
            );

        public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo) =>
            Task.FromResult(
                outcome == "retry"
                    ? new TelemetryEntry
                    {
                        RunId = runId,
                        ProducerId = producerId,
                        SegNo = segNo,
                        Sha256 = "pending"
                    }
                    : null
            );

        public Task<TelemetryInsertResult> Insert(TelemetryEntry entry) => Task.FromResult(new TelemetryInsertResult("inserted", entry));
        public Task SaveToken(TelemetryToken token) => Task.CompletedTask;
        public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) => Task.FromResult(false);
    }
}
