using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class PersistenceSaveReceiptMongoTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 10, 9, 18, 14, 21, 108, DateTimeKind.Utc);
    private const int Server = 2302;
    private const string HashA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string HashB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly IMongoDatabase _database;
    private readonly PersistenceSessionsService _subject;

    public PersistenceSaveReceiptMongoTests()
    {
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"persistence-receipt-{ObjectId.GenerateNewId()}");
        _subject = new PersistenceSessionsService(
            new PersistenceSessionsContext(new MongoCollectionFactory(_database), _database),
            new Mock<IUksfLogger>().Object
        );
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task ExactRetry_WritesOnce_AndALostResponseRetryIsDuplicate()
    {
        var first = await Commit("profile", "save-a", HashA, "first", T0);
        var lost = await Commit("profile", "save-a", HashA, "first-retry", T0);

        first.IsReceipt.Should().BeTrue();
        first.Status.Should().Be(SaveCommitStatus.Committed);
        first.SaveId.Should().Be("save-a");
        first.Sha256.Should().Be(HashA);
        lost.IsReceipt.Should().BeTrue();
        lost.Status.Should().Be(SaveCommitStatus.Duplicate);
        var stored = Stored("profile");
        stored.Should().ContainSingle();
        stored[0].DeletedObjects.Should().Equal("first");
        stored[0].SaveId.Should().Be("save-a");
        stored[0].BodySha256.Should().Be(HashA);
        stored[0].ServerPort.Should().Be(Server);
    }

    [Fact]
    public async Task SameSaveIdAndHash_FromAnotherPort_WithinTenMinutes_IsRefused()
    {
        await Commit("profile", "save-a", HashA, "first", T0);

        var act = () => Commit("profile", "save-a", HashA, "retry", T0, 2303);

        await act.Should().ThrowAsync<PersistenceSlotConflictException>();
        var stored = Stored("profile").Should().ContainSingle().Subject;
        stored.DeletedObjects.Should().Equal("first");
        stored.ServerPort.Should().Be(Server);
    }

    [Fact]
    public async Task SameSaveIdAndHash_FromAnotherPort_AfterTenMinutes_IsDuplicate()
    {
        await Commit("profile", "save-a", HashA, "first", T0);
        await _database.GetCollection<DomainPersistenceSession>("persistenceSessions")
                       .UpdateOneAsync(x => x.Key == "profile", Builders<DomainPersistenceSession>.Update.Set(x => x.SavedAt, DateTime.UtcNow.AddMinutes(-11)));

        var retry = await Commit("profile", "save-a", HashA, "retry", T0, 2303);

        retry.IsReceipt.Should().BeTrue();
        retry.Status.Should().Be(SaveCommitStatus.Duplicate);
        Stored("profile").Should().ContainSingle().Which.DeletedObjects.Should().Equal("first");
    }

    [Fact]
    public async Task ConflictingBytes_ForTheSameSaveId_FailWithNoReceipt()
    {
        await Commit("profile", "save-a", HashA, "first", T0);

        var conflict = await Commit("profile", "save-a", HashB, "other-bytes", T0);

        conflict.IsReceipt.Should().BeFalse();
        conflict.Status.Should().Be(SaveCommitStatus.Conflict);
        var stored = Stored("profile").Should().ContainSingle().Subject;
        stored.DeletedObjects.Should().Equal("first");
        stored.BodySha256.Should().Be(HashA);
    }

    [Fact]
    public async Task LateOlderSave_CannotReplaceANewerSave_AndIsNotConfirmed()
    {
        var newer = await Commit("profile", "save-new", HashB, "newer", T0.AddMinutes(5));
        var late = await Commit("profile", "save-old", HashA, "older", T0);

        newer.Status.Should().Be(SaveCommitStatus.Committed);
        late.IsReceipt.Should().BeFalse();
        late.Status.Should().Be(SaveCommitStatus.Superseded);
        Stored("profile").Should().ContainSingle().Which.DeletedObjects.Should().Equal("newer");
    }

    [Fact]
    public async Task ReplacedSave_IsNotFalselyConfirmedWhenItsResponseWasLost()
    {
        await Commit("profile", "save-a", HashA, "first", T0);
        await Commit("profile", "save-b", HashB, "second", T0.AddMinutes(1));

        var retry = await Commit("profile", "save-a", HashA, "first", T0);

        retry.IsReceipt.Should().BeFalse();
        retry.Status.Should().Be(SaveCommitStatus.Superseded);
        Stored("profile").Should().ContainSingle().Which.DeletedObjects.Should().Equal("second");
    }

    [Fact]
    public async Task MixedProtocols_BothWrite_AndAnUnversionedWriteDoesNotReplaceAReceiptSave()
    {
        var protocol2 = await _subject.SaveAsync("legacy", Save("protocol-2"), "session-2", T0);
        var protocol3 = await Commit("receipt", "save-c", HashA, "protocol-3", T0);
        await Commit("mixed", "save-d", HashA, "receipt-body", T0.AddMinutes(1));
        var unversioned = await _subject.SaveAsync("mixed", Save("unversioned"), "session-old", serverPort: Server);
        var stampedOld = await _subject.SaveAsync("mixed", Save("stamped-old"), "session-old", T0, serverPort: Server);
        var upgraded = await Commit("legacy", "save-e", HashB, "upgraded", T0.AddMinutes(2));

        protocol2.Should().BeTrue();
        protocol3.Status.Should().Be(SaveCommitStatus.Committed);
        protocol3.IsReceipt.Should().BeTrue();
        unversioned.Should().BeFalse();
        stampedOld.Should().BeFalse();
        upgraded.Status.Should().Be(SaveCommitStatus.Committed);
        Stored("legacy").Should().ContainSingle().Which.DeletedObjects.Should().Equal("upgraded");
        Stored("mixed").Should().ContainSingle().Which.DeletedObjects.Should().Equal("receipt-body");
        Stored("receipt").Should().ContainSingle().Which.SaveId.Should().Be("save-c");
    }

    private Task<SaveCommitResult> Commit(string key, string saveId, string sha256, string marker, DateTime enqueuedAt, int serverPort = Server) =>
        _subject.HandleReceiptSaveAsync(key, "session", SaveData(marker), enqueuedAt, saveId, sha256, serverPort);

    private static Dictionary<string, object> SaveData(string marker) =>
        new()
        {
            ["objects"] = new List<object>(),
            ["players"] = new Dictionary<string, object>(),
            ["deletedObjects"] = new List<object> { marker }
        };

    private static DomainPersistenceSession Save(string marker) => new() { DeletedObjects = [marker] };

    private List<DomainPersistenceSession> Stored(string key) =>
        _database.GetCollection<DomainPersistenceSession>("persistenceSessions").Find(x => x.Key == key).ToList();
}
