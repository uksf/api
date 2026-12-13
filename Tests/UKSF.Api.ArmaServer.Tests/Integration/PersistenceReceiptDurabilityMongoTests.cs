using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class PersistenceReceiptDurabilityMongoTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 10, 9, 18, 14, 21, 108, DateTimeKind.Utc);
    private const int Server = 2302;
    private const string HashA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string HashB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly ConcurrentQueue<BsonDocument> _commands = new();
    private readonly PersistenceSessionsService _subject;

    public PersistenceReceiptDurabilityMongoTests()
    {
        var settings = MongoClientSettings.FromConnectionString(_runner.ConnectionString);
        settings.ClusterConfigurator = builder =>
            builder.Subscribe<CommandStartedEvent>(command => _commands.Enqueue(command.Command.DeepClone().AsBsonDocument));
        var database = new MongoClient(settings).GetDatabase($"persistence-durable-{ObjectId.GenerateNewId()}");
        _subject = new PersistenceSessionsService(
            new PersistenceSessionsContext(new MongoCollectionFactory(database), database),
            new Mock<IUksfLogger>().Object
        );
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task ReceiptWrite_SetsAWriteConcernTimeoutUnderTheSenderRequestTimeout()
    {
        await Commit("save-a", HashA, "first", T0);

        var writes = _commands.Where(IsWrite).ToList();
        writes.Should().NotBeEmpty();
        foreach (var write in writes)
        {
            var concern = write["writeConcern"].AsBsonDocument;
            concern["wtimeout"].ToInt32().Should().Be((int)PersistenceReceiptCommit.AcknowledgementBudget.TotalMilliseconds);
            PersistenceReceiptCommit.AcknowledgementBudget.Should().BeLessThan(TimeSpan.FromSeconds(30));
        }
    }

    [Fact]
    public async Task DuplicatePath_WritesJournaledMajority_AndReadsMajorityFromThePrimary()
    {
        await Commit("save-a", HashA, "first", T0);
        _commands.Clear();

        var duplicate = await Commit("save-a", HashA, "first-retry", T0);

        duplicate.Status.Should().Be(SaveCommitStatus.Duplicate);
        var writes = _commands.Where(IsWrite).ToList();
        writes.Should().NotBeEmpty();
        foreach (var write in writes)
        {
            write["writeConcern"]["w"].AsString.Should().Be("majority");
            write["writeConcern"]["j"].AsBoolean.Should().BeTrue();
        }

        var finds = _commands.Where(command => command.Contains("find")).ToList();
        finds.Should().NotBeEmpty();
        foreach (var find in finds)
        {
            find["readConcern"]["level"].AsString.Should().Be("majority");
            if (find.Contains("$readPreference"))
            {
                find["$readPreference"]["mode"].AsString.Should().Be("primary");
            }
        }
    }

    [Fact]
    public async Task ReplacingSave_WritesJournaledMajority()
    {
        await Commit("save-a", HashA, "first", T0);
        _commands.Clear();

        var newer = await Commit("save-b", HashB, "second", T0.AddMinutes(1));

        newer.Status.Should().Be(SaveCommitStatus.Committed);
        var updates = _commands.Where(command => command.Contains("findAndModify") || command.Contains("update")).ToList();
        updates.Should().NotBeEmpty();
        foreach (var update in updates)
        {
            update["writeConcern"]["w"].AsString.Should().Be("majority");
            update["writeConcern"]["j"].AsBoolean.Should().BeTrue();
        }
    }

    [Fact]
    public async Task ConcurrentExactRetry_OfANewerSave_IsDuplicateNotSuperseded()
    {
        await Commit("save-old", HashA, "older", T0);

        for (var round = 0; round < 24; round++)
        {
            var saveId = $"save-{round:x4}";
            var sha256 = $"{round:x2}".PadLeft(64, 'a');
            var saves = Enumerable.Range(0, 4).Select(_ => Commit(saveId, sha256, $"marker-{round}", T0.AddMinutes(round + 1)));
            var results = await Task.WhenAll(saves);
            results.Count(result => result.Status == SaveCommitStatus.Committed).Should().Be(1);
            results.Count(result => result.Status == SaveCommitStatus.Duplicate).Should().Be(3);
        }
    }

    private Task<SaveCommitResult> Commit(string saveId, string sha256, string marker, DateTime enqueuedAt) =>
        _subject.HandleReceiptSaveAsync("Altis_op_iron_anvil", "sess-iron-anvil", SaveData(marker), enqueuedAt, saveId, sha256, Server);

    private static Dictionary<string, object> SaveData(string marker) =>
        new()
        {
            ["objects"] = new List<object>(),
            ["players"] = new Dictionary<string, object>(),
            ["deletedObjects"] = new List<object> { marker }
        };

    private static bool IsWrite(BsonDocument command) => command.Contains("insert") || command.Contains("update") || command.Contains("findAndModify");
}
