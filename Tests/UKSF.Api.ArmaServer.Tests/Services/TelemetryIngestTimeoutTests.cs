using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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
public sealed class TelemetryIngestTimeoutTests
{
    private static readonly DateTimeOffset Now = new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task IndexTimeout_WithNoCommittedSegment_QuarantinesTheLaunch()
    {
        using var home = new Home();
        var index = new TimingOutIndex();
        var service = home.Open(index);
        var body = Body("timeout-none", 4);
        var folder = Plant(service, home.Spool, "none", ("seg.open", body));
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeFalse();
        service.Launches.All().Single().Copied.Should().BeTrue();
        index.Gets.Should().BeGreaterThan(0);
        Archived(home.Archive, body).Should().BeFalse();
        var moved = Directory.GetFiles(Path.Combine(home.Root, "telemetry-quarantine"), "seg.open", SearchOption.AllDirectories)
                             .Should()
                             .ContainSingle()
                             .Subject;
        File.ReadAllText(moved).Should().Be(body);
        warnings.Should().Contain(x => x is TimeoutException);
        warnings.Should().Contain(x => x.Message.Contains("none", StringComparison.Ordinal));
    }

    [Fact]
    public async Task IndexTimeout_WithOneCommittedSegment_QuarantinesTheLaunch()
    {
        using var home = new Home();
        var index = new TimingOutIndex();
        var service = home.Open(index);
        var committed = Body("timeout-kept", 4);
        var pending = Body("timeout-next", 5);
        File.WriteAllBytes(Path.Combine(home.Archive, Hash(committed)), Encoding.UTF8.GetBytes(committed));
        var folder = Plant(service, home.Spool, "partial", ("0004.open", committed), ("0005.open", pending));
        var warnings = new List<Exception>();

        await TelemetryPendingCopy.Run(service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        Directory.Exists(folder).Should().BeFalse();
        service.Launches.All().Single().Copied.Should().BeTrue();
        index.Gets.Should().BeGreaterThan(0);
        File.ReadAllText(Path.Combine(home.Archive, Hash(committed))).Should().Be(committed);
        Archived(home.Archive, pending).Should().BeFalse();
        var quarantine = Path.Combine(home.Root, "telemetry-quarantine");
        File.ReadAllText(Directory.GetFiles(quarantine, "0004.open", SearchOption.AllDirectories).Should().ContainSingle().Subject).Should().Be(committed);
        File.ReadAllText(Directory.GetFiles(quarantine, "0005.open", SearchOption.AllDirectories).Should().ContainSingle().Subject).Should().Be(pending);
        warnings.Should().Contain(x => x is TimeoutException);
    }

    private static string Plant(TelemetryService service, string spool, string launch, params (string Name, string Body)[] files)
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
            Executable = Path.Combine(spool, "arma3server_x64.exe")
        };
        var folder = Path.Combine(spool, "v3", "s1", "dedi", launch);
        var producer = Path.Combine(folder, "run-1", "7");
        Directory.CreateDirectory(producer);
        foreach (var (name, body) in files) File.WriteAllText(Path.Combine(producer, name), body);
        service.Launches.Save(record);
        return folder;
    }

    private static string Body(string row, int seg) => $"H\trun-1\t7\tdedi\t{seg}\t1710000000000\t0\t0\nS\t{row}\n";
    private static string Hash(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
    private static bool Archived(string archive, string body) => File.Exists(Path.Combine(archive, Hash(body)));

    private sealed class Home : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "ingest-timeout-" + Guid.NewGuid().ToString("N"));
        public string Spool => Path.Combine(Root, "spool");
        public string Archive => Path.Combine(Root, "store");

        public TelemetryService Open(ITelemetryIndex index)
        {
            Directory.CreateDirectory(Spool);
            Directory.CreateDirectory(Archive);
            var values = new Dictionary<string, string>
            {
                ["Telemetry:StorageRoot"] = Archive,
                ["Telemetry:StateRoot"] = Path.Combine(Root, "state"),
                ["Telemetry:SpoolRoot"] = Spool
            };
            return new TelemetryService(index, new ConfigurationBuilder().AddInMemoryCollection(values).Build(), new FixedClock());
        }

        public void Dispose()
        {
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TimingOutIndex : ITelemetryIndex
    {
        public int Gets { get; private set; }

        public Task<TelemetryEntry> Get(string runId, int producerId, int segNo)
        {
            Gets++;
            return Task.FromException<TelemetryEntry>(new TimeoutException("server selection timeout"));
        }

        public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo) => Get(runId, producerId, segNo);

        public Task<TelemetryInsertResult> Insert(TelemetryEntry entry) => Task.FromResult(new TelemetryInsertResult("inserted", entry));

        public Task SaveToken(TelemetryToken token) => Task.CompletedTask;

        public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) => Task.FromResult(false);
    }
}
