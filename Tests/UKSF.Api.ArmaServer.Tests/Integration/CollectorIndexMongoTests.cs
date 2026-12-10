using System;
using System.Linq;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Collector;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class CollectorIndexMongoTests : IDisposable
{
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly IMongoDatabase _database;
    private readonly CollectorIndex _index;

    public CollectorIndexMongoTests()
    {
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"collector-{ObjectId.GenerateNewId()}");
        _index = new CollectorIndex(_database);
    }

    [Fact]
    public async Task Index_EnforcesUniqueSegmentAndManifestKeys()
    {
        var segment = new CollectorEntry
        {
            RunId = "run",
            ProducerId = 1,
            SegNo = 3,
            Sha256 = "first"
        };
        var manifest = new CollectorEntry
        {
            RunId = "run",
            ProducerId = 1,
            SegNo = null,
            Sha256 = "manifest"
        };
        await _index.Insert(segment);
        await _index.Insert(manifest);
        var existing = await _index.Insert(
            new CollectorEntry
            {
                RunId = "run",
                ProducerId = 1,
                SegNo = 3,
                Sha256 = "other"
            }
        );
        existing.Sha256.Should().Be("first");
        var existingManifest = await _index.Insert(
            new CollectorEntry
            {
                RunId = "run",
                ProducerId = 1,
                SegNo = null,
                Sha256 = "other"
            }
        );
        existingManifest.Sha256.Should().Be("manifest");
        var indexes = await _database.GetCollection<CollectorEntry>("collectorSegments").Indexes.ListAsync();
        indexes.ToList().Single(x => x["name"] == "ix_run_producer_segment")["unique"].AsBoolean.Should().BeTrue();
    }

    [Fact]
    public async Task Token_RequiresMatchingScopeAndUnexpiredTime()
    {
        var now = DateTime.UtcNow;
        await _index.SaveToken(
            new CollectorToken
            {
                Hash = "hash",
                RunId = "run",
                ProducerId = 1,
                ExpiresAt = now.AddDays(1)
            }
        );
        (await _index.ValidToken("hash", "run", 1, now)).Should().BeTrue();
        (await _index.ValidToken("hash", "other", 1, now)).Should().BeFalse();
        (await _index.ValidToken("hash", "run", 2, now)).Should().BeFalse();
        (await _index.ValidToken("hash", "run", 1, now.AddDays(2))).Should().BeFalse();
    }

    public void Dispose() => _runner.Dispose();
}
