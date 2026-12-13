using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

[Collection("telemetry-spool")]
public class TelemetryCopyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "telemetry-copy-" + Guid.NewGuid().ToString("N"));
    private readonly string _spool = Path.Combine(Path.GetTempPath(), "telemetry-copy-spool-" + Guid.NewGuid().ToString("N"));
    private readonly TelemetryMemoryIndex _index = new();

    private TelemetryService Service() =>
        new(
            _index,
            new ConfigurationBuilder().AddInMemoryCollection(
                                          new Dictionary<string, string> { ["Telemetry:StorageRoot"] = _root, ["Telemetry:StateRoot"] = _root + "-state" }
                                      )
                                      .Build()
        );

    [Fact]
    public async Task ExitedTornOpen_StoresExactlyTheCompleteLines()
    {
        var complete = "H\trun-1\t7\tdedi\t4\t1710000000000\t12\t3\nS\tkept\n";
        var folder = Write("dedi", "seg.open", Encoding.UTF8.GetBytes(complete + "S\ttorn"));
        var before = Snapshot(folder);

        await TelemetryExitCopy.Copy(Service(), folder, OwnedProcessState.Gone);

        var stored = File.ReadAllText(Path.Combine(_root, Hash(complete)));
        stored.Should().Be(complete);
        Same(before, Snapshot(folder));
    }

    [Fact]
    public async Task LiveOrUnknown_StoresNothing()
    {
        var folder = Write("dedi", "seg.open", Encoding.UTF8.GetBytes("H\trun-1\t7\tdedi\t4\t1710000000000\t0\t0\nS\tlive\n"));

        await TelemetryExitCopy.Copy(Service(), folder, OwnedProcessState.Matches);
        await TelemetryExitCopy.Copy(Service(), folder, OwnedProcessState.Unknown);

        Directory.Exists(_root).Should().BeFalse();
        (await _index.Get("run-1", 7, 4)).Should().BeNull();
    }

    [Fact]
    public async Task SecondCopy_AddsNoSecondObject()
    {
        var body = "H\trun-1\t7\tdedi\t4\t1710000000000\t0\t0\nS\tonce\n";
        var folder = Write("dedi", "seg.open", Encoding.UTF8.GetBytes(body));
        var service = Service();

        await TelemetryExitCopy.Copy(service, folder, OwnedProcessState.Gone);
        await TelemetryExitCopy.Copy(service, folder, OwnedProcessState.Gone);

        Directory.GetFiles(_root).Should().ContainSingle().Which.Should().Be(Path.Combine(_root, Hash(body)));
        (await _index.Get("run-1", 7, 4)).Sha256.Should().Be(Hash(body));
    }

    [Fact]
    public async Task SealedSegment_UsesUploadReceiptRules()
    {
        var plain = Encoding.UTF8.GetBytes("H\trun-1\t7\tdedi\t3\t1710000000000\t0\t0\nS\tsealed\n");
        var gzip = Gzip(plain);
        var folder = Write("hc-0", "0003.seg.gz", gzip);
        var service = Service();

        await TelemetryExitCopy.Copy(service, folder, OwnedProcessState.Gone);

        var hash = Convert.ToHexStringLower(SHA256.HashData(gzip));
        File.ReadAllBytes(Path.Combine(_root, hash)).Should().Equal(gzip);
        (await service.Store("run-1", 7, 3, hash, new MemoryStream(gzip), default)).Status.Should().Be("duplicate");
        var other = Gzip(Encoding.UTF8.GetBytes("H\trun-1\t7\tdedi\t3\t1710000000000\t0\t0\nS\tother\n"));
        (await service.Store("run-1", 7, 3, Convert.ToHexStringLower(SHA256.HashData(other)), new MemoryStream(other), default)).Status.Should().Be("conflict");
        Directory.GetFiles(_root).Should().ContainSingle().Which.Should().Be(Path.Combine(_root, hash));
    }

    [Fact]
    public async Task Copy_LeavesTheSpoolByteIdentical()
    {
        var folder = Write("dedi", "seg.open", Encoding.UTF8.GetBytes("H\trun-1\t7\tdedi\t1\t1710000000000\t0\t0\nS\trow\npartial"));
        WriteInto(folder, "0001.seg.gz", Gzip(Encoding.UTF8.GetBytes("H\trun-1\t7\tdedi\t2\t1710000000000\t0\t0\nS\tsealed\n")));
        var before = Snapshot(folder);

        await TelemetryExitCopy.Copy(Service(), folder, OwnedProcessState.Gone);

        Same(before, Snapshot(folder));
        Directory.GetFiles(_root).Should().HaveCount(2);
    }

    private static void Same(Dictionary<string, byte[]> before, Dictionary<string, byte[]> after)
    {
        after.Keys.Should().Equal(before.Keys);
        foreach (var pair in before) after[pair.Key].Should().Equal(pair.Value);
    }

    private string Write(string slot, string name, byte[] bytes)
    {
        var launch = Path.Combine(_spool, "v3", "server", slot, "launch1");
        WriteInto(Path.Combine(launch, "run-1", "7"), name, bytes);
        return launch;
    }

    private static void WriteInto(string folder, string name, byte[] bytes)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, name), bytes);
    }

    private static Dictionary<string, byte[]> Snapshot(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).OrderBy(path => path).ToDictionary(path => path, File.ReadAllBytes);

    private static string Hash(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));

    private static byte[] Gzip(byte[] plain)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) gzip.Write(plain);
        return output.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        if (Directory.Exists(_spool)) Directory.Delete(_spool, true);
        if (Directory.Exists(_root + "-state")) Directory.Delete(_root + "-state", true);
    }
}
