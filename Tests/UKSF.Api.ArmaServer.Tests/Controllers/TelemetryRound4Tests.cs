using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Telemetry;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

[Collection("telemetry-spool")]
public sealed class TelemetryRound4Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "telemetry-r4", Guid.NewGuid().ToString("N"));
    private readonly TelemetryMemoryIndex _index = new();
    private readonly List<string> _links = [];

    private IConfiguration Config(string storage = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(
                                      new Dictionary<string, string>
                                          {
                                              ["Telemetry:StorageRoot"] = storage ?? _root, ["Telemetry:StateRoot"] = _root + "-state"
                                          }
                                  )
                                  .Build();

    [Fact]
    public async Task LateFoundWhenTheFileWasAlreadyGood_IsDuplicate()
    {
        var body = "first"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(body));
        Directory.CreateDirectory(_root);
        await File.WriteAllBytesAsync(Path.Combine(_root, hash), body);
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
        result.Receipt.Sha256.Should().Be(hash);
        result.Receipt.Status.Should().Be("duplicate");
    }

    [Fact]
    public async Task RepairThenVerifyingPut_ReceivesAReceipt()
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
        var index = new VisibleAfterRepair { Found = new TelemetryInsertResult("found", found) };
        var service = new TelemetryService(index, Config());
        var repaired = await service.Store("run", 1, 2, hash, new MemoryStream(body), CancellationToken.None);
        repaired.Status.Should().Be("retry");
        repaired.Receipt.Should().BeNull();
        File.ReadAllText(Path.Combine(_root, hash)).Should().Be("first");
        index.Row = found;
        var verified = await service.Store("run", 1, 2, hash, new MemoryStream(body), CancellationToken.None);
        verified.Status.Should().Be("duplicate");
        verified.Receipt.Status.Should().Be("duplicate");
        verified.Receipt.Sha256.Should().Be(hash);
    }

    [Fact]
    public async Task ConflictingPut_KeepsAPreExistingCorruptObject()
    {
        var body = "second"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(body));
        Directory.CreateDirectory(_root);
        await File.WriteAllBytesAsync(Path.Combine(_root, hash), "corrupt"u8.ToArray());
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
        File.ReadAllBytes(Path.Combine(_root, hash)).Should().Equal(body);
    }

    [Fact]
    public void LinkAtComponent47_OverlapsTheMissingChild()
    {
        var archive = Path.Combine(_root, "archive");
        Directory.CreateDirectory(archive);
        var pad = Path.GetFullPath(_root);
        while (Depth(pad) < 46)
        {
            pad = Path.Combine(pad, "p");
            Directory.CreateDirectory(pad);
        }

        var link = Path.Combine(pad, "k");
        _links.Add(link);
        TelemetryRound3Support.Link(link, archive);
        var spool = Path.Combine(link, "missing");
        Depth(link).Should().Be(47);
        Depth(spool).Should().Be(48);
        Action act = () => new TelemetryService(_index, Config(archive)).ValidateSpool(spool);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Preflight_ReadsPrimaryWhenTheDatabasePrefersASecondary()
    {
        var settings = MongoClientSettings.FromConnectionString("mongodb://127.0.0.1:1");
        settings.ReadPreference = ReadPreference.Secondary;
        var database = new MongoClient(settings).GetDatabase("telemetry-pref");
        var index = new TelemetryIndex(database);
        var local = typeof(TelemetryIndex).GetField("_local", BindingFlags.Instance | BindingFlags.NonPublic);
        var collection = (IMongoCollection<TelemetryEntry>)local!.GetValue(index);
        collection!.Settings.ReadPreference.ReadPreferenceMode.Should().Be(ReadPreferenceMode.Primary);
    }

    private static int Depth(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        return full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries).Length;
    }

    public void Dispose()
    {
        foreach (var link in _links)
            if (Directory.Exists(link))
                Directory.Delete(link, false);
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
        if (Directory.Exists(_root + "-state")) Directory.Delete(_root + "-state", true);
    }

    private sealed class VisibleAfterRepair : ITelemetryIndex
    {
        public TelemetryEntry Row { get; set; }
        public TelemetryInsertResult Found { get; init; }
        public Task<TelemetryEntry> Get(string runId, int producerId, int segNo) => Task.FromResult(Row);
        public Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo) => Task.FromResult<TelemetryEntry>(null);
        public Task<TelemetryInsertResult> Insert(TelemetryEntry entry) => Task.FromResult(Found);
        public Task SaveToken(TelemetryToken token) => Task.CompletedTask;
        public Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now) => Task.FromResult(false);
    }
}
