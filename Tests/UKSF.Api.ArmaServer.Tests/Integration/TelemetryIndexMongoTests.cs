using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class TelemetryIndexMongoTests : IDisposable
{
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly IMongoDatabase _database;
    private readonly TelemetryIndex _index;
    private readonly List<string> _findReadConcerns = [];

    public TelemetryIndexMongoTests()
    {
        var settings = MongoClientSettings.FromConnectionString(_runner.ConnectionString);
        settings.ClusterConfigurator = builder => builder.Subscribe<CommandStartedEvent>(command =>
            {
                if (command.CommandName != "find") return;
                _findReadConcerns.Add(command.Command.Contains("readConcern") ? command.Command["readConcern"]["level"].AsString : "");
            }
        );
        _database = new MongoClient(settings).GetDatabase($"telemetry-{ObjectId.GenerateNewId()}");
        _index = new TelemetryIndex(_database);
    }

    [Fact]
    public async Task Index_EnforcesUniqueSegmentKeys()
    {
        var segment = new TelemetryEntry
        {
            RunId = "run",
            ProducerId = 1,
            SegNo = 3,
            Sha256 = "first"
        };
        (await _index.Insert(segment)).Outcome.Should().Be("inserted");
        var existing = await _index.Insert(
            new TelemetryEntry
            {
                RunId = "run",
                ProducerId = 1,
                SegNo = 3,
                Sha256 = "other"
            }
        );
        existing.Outcome.Should().Be("found");
        existing.Entry.Sha256.Should().Be("first");
        var indexes = await _database.GetCollection<TelemetryEntry>("telemetrySegments").Indexes.ListAsync();
        var segmentIndexes = indexes.ToList();
        segmentIndexes.Single(x => x["name"] == "ix_run_producer_segment")["unique"].AsBoolean.Should().BeTrue();
        segmentIndexes.Should().Contain(x => x["name"] == "ix_received_at");
        var tokenIndexes = (await _database.GetCollection<TelemetryToken>("telemetryTokens").Indexes.ListAsync()).ToList();
        tokenIndexes.Should().Contain(x => x["name"] == "ix_token_run");
    }

    [Fact]
    public async Task DuplicateKey_ReadsTheRowWithMajorityConcern()
    {
        var segment = new TelemetryEntry
        {
            RunId = "run",
            ProducerId = 1,
            SegNo = 4,
            Sha256 = "first"
        };
        await _index.Insert(segment);
        _findReadConcerns.Clear();
        var existing = await _index.Insert(
            new TelemetryEntry
            {
                RunId = "run",
                ProducerId = 1,
                SegNo = 4,
                Sha256 = "other"
            }
        );
        existing.Outcome.Should().Be("found");
        existing.Entry.Sha256.Should().Be("first");
        _findReadConcerns.Should().ContainSingle().Which.Should().Be("majority");
        _findReadConcerns.Clear();
        (await _index.Get("missing", 1, 1)).Should().BeNull();
        _findReadConcerns.Should().ContainSingle().Which.Should().Be("majority");
        _findReadConcerns.Clear();
        (await _index.GetLocal("missing", 1, 1)).Should().BeNull();
        _findReadConcerns.Should().ContainSingle().Which.Should().NotBe("majority");
    }

    [Fact]
    public async Task Token_RequiresMatchingScopeAndUnexpiredTime()
    {
        var now = DateTime.UtcNow;
        await _index.SaveToken(
            new TelemetryToken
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
