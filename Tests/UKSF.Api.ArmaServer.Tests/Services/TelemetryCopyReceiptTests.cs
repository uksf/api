using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class TelemetryCopyReceiptTests : IDisposable
{
    private readonly string _id = Guid.NewGuid().ToString("N");
    private static readonly DateTime Started = new(2026, 12, 1, 7, 15, 0, DateTimeKind.Utc);
    private string Store => Path.Combine(Path.GetTempPath(), "telemetry-receipt-store-" + _id);
    private string Spool => Path.Combine(Path.GetTempPath(), "telemetry-receipt-spool-" + _id);
    private string State => Path.Combine(Path.GetTempPath(), "telemetry-receipt-state-" + _id);

    [Fact]
    public async Task SealedAndOpenSibling_StoresOnlyTheSealedFile()
    {
        var plain = "H\trun-1\t7\tdedi\t3\t1710000000000\t0\t0\nS\tsealed\n";
        var gzip = Gzip(Encoding.UTF8.GetBytes(plain));
        var folder = Producer("launch1", "dedi");
        File.WriteAllBytes(Path.Combine(folder, "0003.seg.gz"), gzip);
        File.WriteAllText(Path.Combine(folder, "0003.open"), "H\trun-1\t7\tdedi\t3\t1710000000000\t0\t0\nS\topen\n");
        var service = Service(new TelemetryMemoryIndex());
        Note(service, "launch1", 4242);

        await Copy(service);

        var hash = Convert.ToHexStringLower(SHA256.HashData(gzip));
        File.ReadAllBytes(Path.Combine(Store, hash)).Should().Equal(gzip);
        Directory.GetFiles(Store).Should().ContainSingle().Which.Should().Be(Path.Combine(Store, hash));
        Directory.Exists(folder).Should().BeFalse();
        Reload(service, "launch1").Copied.Should().BeTrue();
    }

    [Fact]
    public async Task StoreRetry_LeavesTheRecordUncopied()
    {
        var body = Body("retry");
        var service = Service(
            new FixedIndex(
                null,
                new TelemetryEntry
                {
                    RunId = "run-1",
                    ProducerId = 7,
                    SegNo = 4,
                    Sha256 = Hash(body)
                }
            )
        );
        Write("launch1", body);
        Note(service, "launch1", 4242);

        await Copy(service);

        Reload(service, "launch1").Copied.Should().BeFalse();
        Directory.GetFiles(Store).Should().BeEmpty();
    }

    [Fact]
    public async Task StoreConflict_LeavesTheRecordUncopied()
    {
        var body = Body("conflict");
        var service = Service(
            new FixedIndex(
                new TelemetryEntry
                {
                    RunId = "run-1",
                    ProducerId = 7,
                    SegNo = 4,
                    Sha256 = new string('b', 64)
                },
                null
            )
        );
        Write("launch1", body);
        Note(service, "launch1", 4242);

        await Copy(service);

        Reload(service, "launch1").Copied.Should().BeFalse();
        Directory.GetFiles(Store).Should().BeEmpty();
    }

    [Fact]
    public async Task BadRecordBesideGood_ArchivesTheGoodRecordButKeepsItsFolder()
    {
        var body = Body("good");
        var service = Service(new TelemetryMemoryIndex());
        Write("good-launch", body);
        Note(service, "good-launch", 4242);
        File.WriteAllText(Path.Combine(State, "broken.json"), "{");

        await Copy(service);

        ReadStored(body).Should().Be(body);
        Reload(service, "good-launch").Ingested.Should().BeTrue();
        Reload(service, "good-launch").Copied.Should().BeFalse();
        Directory.Exists(Path.Combine(Spool, "s1", "dedi", "good-launch")).Should().BeTrue();

        File.Delete(Path.Combine(State, "broken.json"));
        await Copy(service);

        Reload(service, "good-launch").Copied.Should().BeTrue();
        Directory.Exists(Path.Combine(Spool, "s1", "dedi", "good-launch")).Should().BeFalse();
        ReadStored(body).Should().Be(body);
    }

    [Fact]
    public async Task ProbeFailureBesideGood_DoesNotStopTheGoodRecord()
    {
        var body = Body("kept");
        var service = Service(new TelemetryMemoryIndex());
        Write("good-launch", body);
        Note(service, "good-launch", 4242);
        Note(service, "bad-launch", 7);

        await TelemetryPendingCopy.Run(
            service,
            tracked => tracked.ProcessId == 7 ? throw new InvalidOperationException("probe") : OwnedProcessState.Gone,
            _ => { },
            CancellationToken.None
        );

        ReadStored(body).Should().Be(body);
        Reload(service, "good-launch").Copied.Should().BeTrue();
        Reload(service, "bad-launch").Copied.Should().BeFalse();
    }

    [Theory]
    [InlineData("..", "dedi", "launch1")]
    [InlineData("s1", "..", "launch1")]
    [InlineData("s1", "dedi", "..")]
    public async Task TraversalComponent_IsRefused(string server, string slot, string launch) => await Refused(server, slot, launch);

    [Fact]
    public async Task AbsoluteComponent_IsRefused()
    {
        var outside = Path.Combine(Path.GetTempPath(), "telemetry-abs-" + Guid.NewGuid().ToString("N"));
        try
        {
            await Refused("s1", "dedi", outside);
        }
        finally
        {
            if (Directory.Exists(outside)) Directory.Delete(outside, true);
        }
    }

    [Fact]
    public async Task CancelledStartupPass_DoesNotMarkCopied()
    {
        var body = Body("cancel");
        var service = Service(new TelemetryMemoryIndex());
        Write("launch1", body);
        Note(service, "launch1", 4242);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => TelemetryPendingCopy.Run(service, _ => OwnedProcessState.Gone, null, cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        Reload(service, "launch1").Copied.Should().BeFalse();
        Directory.Exists(Store).Should().BeFalse();
    }

    private TelemetryService Service(ITelemetryIndex index) =>
        new(
            index,
            new ConfigurationBuilder().AddInMemoryCollection(
                                          new Dictionary<string, string>
                                          {
                                              ["Telemetry:StorageRoot"] = Store,
                                              ["Telemetry:StateRoot"] = State,
                                              ["Telemetry:SpoolRoot"] = Spool
                                          }
                                      )
                                      .Build(),
            TelemetryFixSupport.CopyClock
        );

    private void Note(TelemetryService service, string launch, int pid) =>
        service.Launches.Save(
            new TelemetryLaunchRecord
            {
                ServerId = "s1",
                Slot = "dedi",
                LaunchId = launch,
                ProcessId = pid,
                StartedAt = Started,
                BootId = "boot-a",
                StartTicks = 10,
                SpoolRoot = Spool
            }
        );

    private void Write(string launch, string body)
    {
        var folder = Producer(launch, "dedi");
        File.WriteAllText(Path.Combine(folder, "seg.open"), body);
    }

    private string Producer(string launch, string slot)
    {
        var folder = Path.Combine(Spool, "s1", slot, launch, "run-1", "7");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private async Task Refused(string server, string slot, string launch)
    {
        var body = Body("escaped");
        var escaped = Path.GetFullPath(Path.Combine(Spool, server, slot, launch, "run-1", "7"));
        Directory.CreateDirectory(escaped);
        var canary = Path.Combine(escaped, "seg.open");
        File.WriteAllText(canary, body);
        var before = File.ReadAllBytes(canary);
        var service = Service(new TelemetryMemoryIndex());
        service.Launches.Save(
            new TelemetryLaunchRecord
            {
                ServerId = server,
                Slot = slot,
                LaunchId = launch,
                ProcessId = 4242,
                StartedAt = Started,
                BootId = "boot-a",
                StartTicks = 10,
                SpoolRoot = Spool
            }
        );

        var warnings = new List<Exception>();
        await TelemetryPendingCopy.Run(service, _ => OwnedProcessState.Gone, warnings.Add, CancellationToken.None);

        warnings.Should().ContainSingle(x => x.Message == "Invalid telemetry path component");
        service.Launches.All().Should().Contain(record => record.LaunchId == launch).Which.Copied.Should().BeFalse();
        Directory.Exists(Store).Should().BeFalse();
        File.ReadAllBytes(canary).Should().Equal(before);
    }

    private static Task Copy(TelemetryService service) => TelemetryPendingCopy.Run(service, _ => OwnedProcessState.Gone, null, CancellationToken.None);

    private static TelemetryLaunchRecord Reload(TelemetryService service, string launch) =>
        service.Launches.All().Should().Contain(record => record.LaunchId == launch).Which;

    private string ReadStored(string body) => File.ReadAllText(Path.Combine(Store, Hash(body)));
    private static string Body(string row) => $"H\trun-1\t7\tdedi\t4\t1710000000000\t0\t0\nS\t{row}\n";
    private static string Hash(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));

    private static byte[] Gzip(byte[] plain)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) gzip.Write(plain);
        return output.ToArray();
    }

    public void Dispose()
    {
        foreach (var path in new[] { Store, Spool, State })
            if (Directory.Exists(path))
                Directory.Delete(path, true);
    }

    private sealed class FixedIndex(TelemetryEntry remote, TelemetryEntry local) : ITelemetryIndex
    {
        public Task<TelemetryEntry> Get(string runId, int producerId, int segNo) => Task.FromResult(remote);
        public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo) => Task.FromResult(local);
        public Task<TelemetryInsertResult> Insert(TelemetryEntry entry) => Task.FromResult(new TelemetryInsertResult("retry", null));
        public Task SaveToken(TelemetryToken token) => Task.CompletedTask;
        public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) => Task.FromResult(false);
    }
}
