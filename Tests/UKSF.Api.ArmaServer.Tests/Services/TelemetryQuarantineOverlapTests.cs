using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryQuarantineOverlapTests
{
    private static readonly DateTimeOffset Now = new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task QuarantineEqualToArchive_StaysPending()
    {
        var home = Home();
        try
        {
            var spool = Path.Combine(home, "spool");
            var archive = Path.Combine(home, "telemetry-quarantine");
            var service = Open(home, spool, archive);
            var (folder, segment) = Plant(service, spool, "equal");
            var warnings = new List<Exception>();

            await TelemetryPendingCopy.Run(service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

            Directory.Exists(folder).Should().BeTrue();
            File.Exists(segment).Should().BeTrue();
            service.Launches.All().Single().Copied.Should().BeFalse();
            warnings.Should().Contain(x => x.Message.Contains("equal", StringComparison.Ordinal) && x.InnerException is IOException);
            if (Directory.Exists(archive)) Directory.GetFiles(archive, "seg.open", SearchOption.AllDirectories).Should().BeEmpty();
        }
        finally
        {
            Delete(home);
        }
    }

    [Fact]
    public async Task QuarantineInsideArchive_StaysPending()
    {
        var home = Home();
        var quarantine = Path.Combine(home, "telemetry-quarantine");
        try
        {
            var spool = Path.Combine(home, "spool");
            var archive = Path.Combine(home, "store");
            var landed = Path.Combine(archive, "landed");
            Directory.CreateDirectory(landed);
            Link(quarantine, landed);
            var service = Open(home, spool, archive);
            var (folder, segment) = Plant(service, spool, "inside");
            var warnings = new List<Exception>();

            await TelemetryPendingCopy.Run(service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

            Directory.Exists(folder).Should().BeTrue();
            File.Exists(segment).Should().BeTrue();
            service.Launches.All().Single().Copied.Should().BeFalse();
            warnings.Should().Contain(x => x.Message.Contains("inside", StringComparison.Ordinal) && x.InnerException is IOException);
            Directory.GetFiles(archive, "seg.open", SearchOption.AllDirectories).Should().BeEmpty();
        }
        finally
        {
            if (Directory.Exists(quarantine)) Directory.Delete(quarantine);
            Delete(home);
        }
    }

    [SymbolicLinkFact]
    public async Task QuarantineSymlinkToAnotherSpool_StaysPending()
    {
        var previous = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", null);
        var home = Home();
        try
        {
            var installA = Path.Combine(home, "a");
            var installB = Path.Combine(home, "b");
            var spoolA = Path.Combine(installA, "uksf_telemetry");
            var spoolB = Path.Combine(installB, "uksf_telemetry");
            Directory.CreateDirectory(spoolA);
            Directory.CreateDirectory(spoolB);
            var quarantine = Path.Combine(installA, "telemetry-quarantine");
            Directory.CreateSymbolicLink(quarantine, spoolB);
            var service = Open(home, null, Path.Combine(home, "store"));
            var (folder, segment) = Plant(service, spoolA, "alias", ArmaServerExecutable.PathIn(installA));
            var warnings = new List<Exception>();

            await TelemetryPendingCopy.Run(service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

            Directory.Exists(folder).Should().BeTrue();
            File.Exists(segment).Should().BeTrue();
            service.Launches.All().Single().Copied.Should().BeFalse();
            warnings.Should().Contain(x => x.Message.Contains("alias", StringComparison.Ordinal) && x.InnerException is IOException);
            Directory.GetFiles(spoolB, "seg.open", SearchOption.AllDirectories).Should().BeEmpty();
        }
        finally
        {
            var link = Path.Combine(home, "a", "telemetry-quarantine");
            if (Directory.Exists(link)) Directory.Delete(link);
            Delete(home);
            Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", previous);
        }
    }

    [Fact]
    public async Task LaunchSpoolReadAfterStartup_ProtectsQuarantineDestination()
    {
        var previous = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", null);
        var home = Home();
        try
        {
            var installA = Path.Combine(home, "a");
            var spoolA = Path.Combine(installA, "uksf_telemetry");
            var installB = Path.Combine(installA, "telemetry-quarantine", "nested");
            var spoolB = Path.Combine(installB, "uksf_telemetry");
            var service = Open(home, null, Path.Combine(home, "store"));
            var (folderB, _) = Plant(service, spoolB, "known", ArmaServerExecutable.PathIn(installB));
            Directory.Delete(folderB, true);
            await TelemetryPendingCopy.Run(service, _ => OwnedProcessState.Gone, _ => { }, CancellationToken.None);
            var (folderA, segment) = Plant(service, spoolA, "pending", ArmaServerExecutable.PathIn(installA));
            var warnings = new List<Exception>();

            await TelemetryPendingCopy.Run(service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

            Directory.Exists(folderA).Should().BeTrue();
            File.Exists(segment).Should().BeTrue();
            service.Launches.All().Single(x => x.LaunchId == "pending").Copied.Should().BeFalse();
            warnings.Should().Contain(x => x.Message.Contains("pending", StringComparison.Ordinal) && x.InnerException is IOException);
        }
        finally
        {
            Delete(home);
            Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", previous);
        }
    }

    private static (string Folder, string Segment) Plant(TelemetryService service, string spool, string launch, string executable = null)
    {
        var record = new TelemetryLaunchRecord
        {
            ServerId = "s1",
            Slot = "dedi",
            LaunchId = launch,
            ProcessId = 42,
            StartedAt = Now.UtcDateTime.AddDays(-31),
            BootId = "boot",
            StartTicks = 10,
            SpoolRoot = Path.GetFullPath(spool),
            Executable = executable ?? Path.Combine(spool, "arma3server_x64.exe")
        };
        var folder = Path.Combine(spool, "v3", "s1", "dedi", launch);
        var producer = Path.Combine(folder, "run-1", "7");
        Directory.CreateDirectory(producer);
        var segment = Path.Combine(producer, "seg.open");
        File.WriteAllText(segment, TelemetryFixSupport.Body(launch));
        File.WriteAllText(Path.Combine(producer, "unexpected"), "retain me");
        service.Launches.Save(record);
        return (folder, segment);
    }

    private static TelemetryService Open(string home, string spool, string archive)
    {
        Directory.CreateDirectory(home);
        if (spool is not null) Directory.CreateDirectory(spool);
        var values = new Dictionary<string, string> { ["Telemetry:StorageRoot"] = archive, ["Telemetry:StateRoot"] = Path.Combine(home, "state") };
        if (spool is not null) values["Telemetry:SpoolRoot"] = spool;
        return new TelemetryService(new TelemetryMemoryIndex(), new ConfigurationBuilder().AddInMemoryCollection(values).Build(), new FixedClock());
    }

    private static string Home()
    {
        var home = Path.Combine(Path.GetTempPath(), "quarantine-overlap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        return home;
    }

    private static void Delete(string home)
    {
        if (Directory.Exists(home)) Directory.Delete(home, true);
    }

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
            if (process.ExitCode != 0) throw new IOException(process.StandardError.ReadToEnd() + process.StandardOutput.ReadToEnd());
            return;
        }

        Directory.CreateSymbolicLink(link, target);
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
