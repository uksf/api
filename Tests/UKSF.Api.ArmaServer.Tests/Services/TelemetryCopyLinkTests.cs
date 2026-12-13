using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryCopyLinkTests : GameServerProcessManagerTestBase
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
        var alias = Path.Combine(spool, "alias-target");
        var passed = await support.Launch(
            "s1",
            Path.Combine(support.Home, "arma3server_x64.exe"),
            body,
            true,
            (_, _) =>
            {
                Directory.CreateDirectory(alias);
                if (Directory.Exists(support.Store)) Directory.Delete(support.Store, true);
                Link(support.Store, alias);
            }
        );
        var before = File.ReadAllBytes(Path.Combine(TelemetryFixSupport.Producer(passed, support.LastArgs), "seg.open"));
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        support.Archived(body).Should().BeFalse();
        Directory.EnumerateFiles(spool, "*", SearchOption.AllDirectories).Should().NotContain(path => Path.GetFileName(path) == TelemetryFixSupport.Hash(body));
        File.ReadAllBytes(Path.Combine(TelemetryFixSupport.Producer(passed, support.LastArgs), "seg.open")).Should().Equal(before);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
    }

    [Fact]
    public async Task UnreadableLaunchFolder_Retries()
    {
        var spool = Path.Combine(Path.GetTempPath(), "unread-" + Path.GetRandomFileName());
        using var support = Open(spool, spool);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Present, TelemetryFixSupport.Started, "boot-s1", 10);
        string folder = null;
        var passed = await support.Launch(
            "s1",
            Path.Combine(support.Home, "arma3server_x64.exe"),
            TelemetryFixSupport.Body("unread"),
            false,
            (root, args) =>
            {
                folder = TelemetryFixSupport.LaunchFolder(root, args);
                Directory.CreateDirectory(folder);
                Deny(folder);
            }
        );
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

    private async Task RefuseLink(LinkKind kind)
    {
        var spool = Path.Combine(Path.GetTempPath(), "link-" + Path.GetRandomFileName());
        var outside = Path.Combine(Path.GetTempPath(), "outside-" + Path.GetRandomFileName());
        using var support = Open(spool, spool);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Present, TelemetryFixSupport.Started, "boot-s1", 10);
        var body = TelemetryFixSupport.Body("escaped-" + kind);
        string outsideFile = null;
        var passed = await support.Launch(
            "s1",
            Path.Combine(support.Home, "arma3server_x64.exe"),
            body,
            false,
            (root, args) => outsideFile = Plant(kind, spool, TelemetryFixSupport.LaunchFolder(root, args), outside, body)
        );
        var before = File.ReadAllBytes(outsideFile);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Absent);

        await new GameServerProcessManagerStartup(_mockContext.Object, support.Manager).StartAsync(CancellationToken.None);
        await Task.Delay(500);

        support.Archived(body).Should().BeFalse();
        File.ReadAllBytes(outsideFile).Should().Equal(before);
        support.Service.Launches.All().Should().ContainSingle().Which.Copied.Should().BeFalse();
        support.Logs.Should().Contain(message => message.Contains("failed link ", StringComparison.Ordinal));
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
            Link(Path.GetDirectoryName(Path.GetDirectoryName(launch))!, outside);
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

    private TelemetryFixSupport Open(string config, string env) => new(Parts(), config, env);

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
            if (process.ExitCode != 0) throw new IOException($"mklink failed for {link}");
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
}
