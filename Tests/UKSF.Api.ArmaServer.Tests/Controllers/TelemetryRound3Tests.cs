using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using UKSF.Api.ArmaServer.Telemetry;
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
        TelemetryRound3Support.Link(current, Path.Combine(_root, "data", "releases", "r1"));
        TelemetryRound3Support.Link(spool, Path.Combine(current, "telemetry"));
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
            TelemetryRound3Support.WindowsChild(childDir, session.Environment).Should().Be(absolute);
            TelemetryRound3Support.SetsidChild(childDir, session.Environment).Should().Be(absolute);
            TelemetryRound3Support.UnitChild(childDir, session.Environment).Should().Be(absolute);
        }
        finally
        {
            Environment.SetEnvironmentVariable("UKSF_TELEMETRY_DIR", previous);
        }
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
