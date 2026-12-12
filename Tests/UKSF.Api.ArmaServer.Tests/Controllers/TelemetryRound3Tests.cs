using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

[Collection("telemetry-spool")]
public sealed class TelemetryRound3Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "telemetry-r3", Guid.NewGuid().ToString("N"));
    private readonly TelemetryMemoryIndex _index = new();

    private IConfiguration Config(string storage = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(
                                      new Dictionary<string, string>
                                          {
                                              ["Telemetry:StorageRoot"] = storage ?? _root, ["Telemetry:StateRoot"] = _root + "-state"
                                          }
                                  )
                                  .Build();

    [Fact]
    public void NestedLinkTarget_OverlapsInBothOrders()
    {
        var real = Path.Combine(_root, "data", "releases", "r1", "telemetry");
        var current = Path.Combine(_root, "srv", "current");
        var spool = Path.Combine(_root, "srv", "spool");
        Directory.CreateDirectory(real);
        Directory.CreateDirectory(Path.GetDirectoryName(current)!);
        Link(current, Path.Combine(_root, "data", "releases", "r1"));
        Link(spool, Path.Combine(current, "telemetry"));
        Action spoolContainsArchive = () => new TelemetryService(_index, Config(Path.Combine(real, "archive"))).ValidateSpool(spool);
        spoolContainsArchive.Should().Throw<InvalidOperationException>();
        Action archiveContainsSpool = () => new TelemetryService(_index, Config(Path.Combine(spool, "notyet", "archive"))).ValidateSpool(real);
        archiveContainsSpool.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void SpoolOf_KeepsTheFilesystemRoot()
    {
        var volume = Path.GetPathRoot(Path.GetFullPath(_root));
        TelemetryPaths.SpoolOf(Path.Combine(volume, "v3", "server", "dedi", "launch")).Should().Be(volume);
    }

    [Fact]
    public void RecordedVolumeRoot_OverlapsAfterOverrideChanges()
    {
        Directory.CreateDirectory(_root + "-state");
        var volume = Path.GetPathRoot(Path.GetFullPath(_root));
        new TelemetryLaunchStore(_root + "-state").Save(
            new TelemetryLaunchRecord
            {
                LaunchId = "launch",
                ServerId = "server",
                Slots =
                [
                    new TelemetrySlotRecord
                    {
                        Slot = "dedi", Folder = Path.Combine(volume, "v3", "server", "dedi", "launch")
                    }
                ]
            }
        );
        var previous = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", Path.Combine(Path.GetTempPath(), "telemetry-unrelated-" + Guid.NewGuid().ToString("N")));
        try
        {
            Action act = () => new TelemetryService(_index, Config());
            act.Should().Throw<InvalidOperationException>();
        }
        finally
        {
            Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", previous);
        }
    }

    [Fact]
    public async Task LocalRowOnMajorityMiss_ReturnsRetryAndPublishesNothing()
    {
        var body = "second"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(body));
        var local = new TelemetryEntry
        {
            RunId = "run",
            ProducerId = 1,
            SegNo = 2,
            Sha256 = new string('b', 64),
            Bytes = 5
        };
        var index = new LateIndex { Local = local };
        var service = new TelemetryService(index, Config());
        var result = await service.Store("run", 1, 2, hash, new MemoryStream(body), CancellationToken.None);
        result.Status.Should().Be("retry");
        result.Receipt.Should().BeNull();
        index.Inserted.Should().BeFalse();
        Directory.GetFiles(_root).Should().NotContain(path => Path.GetFileName(path) == hash);
    }

    [Fact]
    public async Task FoundAfterMajorityMiss_IsDuplicateNotCommitted()
    {
        var body = "first"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(body));
        var found = new TelemetryEntry
        {
            RunId = "run",
            ProducerId = 1,
            SegNo = 2,
            Sha256 = hash,
            Bytes = body.Length
        };
        var service = new TelemetryService(new LateIndex { Found = new TelemetryInsertResult("found", found) }, Config());
        var result = await service.Store("run", 1, 2, hash, new MemoryStream(body), CancellationToken.None);
        result.Status.Should().Be("duplicate");
        result.Receipt.Status.Should().Be("duplicate");
        File.ReadAllText(Path.Combine(_root, hash)).Should().Be("first");
    }

    [Fact]
    public async Task FoundConflictAfterMajorityMiss_PublishesNothing()
    {
        var body = "second"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(body));
        var found = new TelemetryEntry
        {
            RunId = "run",
            ProducerId = 1,
            SegNo = 2,
            Sha256 = new string('b', 64),
            Bytes = 5
        };
        var service = new TelemetryService(new LateIndex { Found = new TelemetryInsertResult("found", found) }, Config());
        var result = await service.Store("run", 1, 2, hash, new MemoryStream(body), CancellationToken.None);
        result.Status.Should().Be("conflict");
        result.Receipt.Should().BeNull();
        Directory.GetFiles(_root).Should().NotContain(path => Path.GetFileName(path) == hash);
    }

    [Fact]
    public void ChildReceivesTheRecordedAbsoluteSpoolOnEveryLaunchPath()
    {
        var previous = Environment.GetEnvironmentVariable("UKSF_TELEMETRY_DIR");
        var relative = "rel-spool-" + Guid.NewGuid().ToString("N");
        var childDir = Path.Combine(_root, "child");
        Directory.CreateDirectory(childDir);
        Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", relative);
        try
        {
            var absolute = Path.GetFullPath(relative);
            var service = new TelemetryService(_index, Config());
            var session = TelemetryLaunchSession.Begin("server", Path.Combine(childDir, "arma.exe"), 0, service);
            var record = service.Launches.All().Should().ContainSingle().Subject;
            session.Environment["UKSF_TELEMETRY_DIR"].Should().Be(absolute);
            record.Slots.Should().ContainSingle().Which.Folder.Should().Be(Path.Combine(absolute, "v3", "server", "dedi", record.LaunchId));
            absolute.Should().NotBe(Path.Combine(childDir, relative));
            if (!OperatingSystem.IsWindows()) return;
            WindowsChild(childDir, session.Environment).Should().Be(absolute);
            SetsidChild(childDir, session.Environment).Should().Be(absolute);
            UnitChild(childDir, session.Environment).Should().Be(absolute);
        }
        finally
        {
            Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", previous);
        }
    }

    private static string WindowsChild(string childDir, IReadOnlyDictionary<string, string> environment)
    {
        var output = Path.Combine(childDir, "wmi.txt");
        var pid = new ProcessUtilities().LaunchManagedProcess("cmd.exe", $"/c set UKSF_TELEMETRY_DIR> \"{output}\"", ProcessPriorityClass.Normal, environment);
        Wait(pid, output);
        return ReadValue(output);
    }

    private static string SetsidChild(string childDir, IReadOnlyDictionary<string, string> environment)
    {
        var info = LinuxProcesses.SetsidStartInfo(Path.Combine(childDir, "arma.exe"), "", ProcessPriorityClass.Normal, DateTime.UnixEpoch, environment);
        info.WorkingDirectory.Should().Be(childDir);
        return ChildValue(info.WorkingDirectory, info.Environment);
    }

    private static string UnitChild(string childDir, IReadOnlyDictionary<string, string> environment)
    {
        var spec = LinuxProcesses.UnitSpec(
            childDir,
            Path.Combine(childDir, "unit.rpt"),
            "cmd.exe",
            ["/c", "set", "UKSF_TELEMETRY_DIR"],
            ProcessPriorityClass.Normal,
            environment
        );
        var parts = spec.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        parts[0].Should().Be(childDir);
        var command = parts.Skip(2).ToList();
        command[0].Should().Be("env");
        var applied = new Dictionary<string, string>();
        var index = 1;
        for (; index < command.Count && command[index].Contains('='); index++)
        {
            var split = command[index].IndexOf('=');
            applied[command[index][..split]] = command[index][(split + 1)..];
        }

        command[index].Should().Be("cmd.exe");
        return ChildValue(parts[0], applied);
    }

    private static string ChildValue(string workingDirectory, IEnumerable<KeyValuePair<string, string>> environment)
    {
        var probe = new ProcessStartInfo("cmd.exe")
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            ArgumentList =
            {
                "/c",
                "set",
                "UKSF_TELEMETRY_DIR"
            }
        };
        foreach (var pair in environment.Where(pair => pair.Key == "UKSF_TELEMETRY_DIR")) probe.Environment[pair.Key] = pair.Value;
        using var process = Process.Start(probe);
        var line = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit(5000).Should().BeTrue();
        line.Should().StartWith("UKSF_TELEMETRY_DIR=");
        return line["UKSF_TELEMETRY_DIR=".Length..];
    }

    private static void Wait(int pid, string output)
    {
        try
        {
            Process.GetProcessById(pid).WaitForExit(5000);
        }
        catch (ArgumentException) { }

        for (var attempt = 0; attempt < 20 && !File.Exists(output); attempt++) Thread.Sleep(50);
    }

    private static string ReadValue(string output)
    {
        var line = File.ReadAllText(output).Trim();
        line.Should().StartWith("UKSF_TELEMETRY_DIR=");
        return line["UKSF_TELEMETRY_DIR=".Length..];
    }

    private sealed class LateIndex : ITelemetryIndex
    {
        public TelemetryEntry Local { get; init; }
        public TelemetryInsertResult Found { get; init; }
        public bool Inserted { get; private set; }

        public Task<TelemetryEntry> Get(string runId, int producerId, int segNo) => Task.FromResult<TelemetryEntry>(null);

        public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo) => Task.FromResult(Local);

        public Task<TelemetryInsertResult> Insert(TelemetryEntry entry)
        {
            Inserted = true;
            return Task.FromResult(Found);
        }

        public Task SaveToken(TelemetryToken token) => Task.CompletedTask;

        public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) => Task.FromResult(false);
    }

    private static void Link(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            using var process = Process.Start(
                new ProcessStartInfo("cmd.exe", $"/c mklink /D \"{link}\" \"{target}\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            );
            process.WaitForExit();
            if (process.ExitCode == 0) return;
            using var junction = Process.Start(
                new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            );
            junction.WaitForExit();
            if (junction.ExitCode != 0) throw new InvalidOperationException(process.StandardError.ReadToEnd() + junction.StandardError.ReadToEnd());
            return;
        }

        Directory.CreateSymbolicLink(link, target);
    }

    public void Dispose()
    {
        foreach (var link in new[] { Path.Combine(_root, "srv", "spool"), Path.Combine(_root, "srv", "current") })
            if (Directory.Exists(link))
                Directory.Delete(link, false);
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        if (Directory.Exists(_root + "-state")) Directory.Delete(_root + "-state", true);
    }
}
