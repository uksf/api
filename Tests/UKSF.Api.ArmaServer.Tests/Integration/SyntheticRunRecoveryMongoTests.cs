using System;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ScheduledActions;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class SyntheticRunRecoveryMongoTests : IDisposable
{
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly GameDataExportsContext _exports;
    private readonly Mock<IGameDataExportsContext> _failingOnce = new();
    private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Mock<IArmaSyntheticLaunchGate> _gate = new();

    public SyntheticRunRecoveryMongoTests()
    {
        var database = new MongoClient(_runner.ConnectionString).GetDatabase($"recovery-{ObjectId.GenerateNewId()}");
        var collections = new MongoCollectionFactory(database);
        _exports = new GameDataExportsContext(collections, Mock.Of<IEventBus>(), database);
        var writes = 0;
        _failingOnce
            .Setup(x => x.UpdateAllMatched(It.IsAny<Expression<Func<DomainGameDataExport, bool>>>(), It.IsAny<UpdateDefinition<DomainGameDataExport>>()))
            .Returns<Expression<Func<DomainGameDataExport, bool>>, UpdateDefinition<DomainGameDataExport>>((filter, update) =>
                ++writes == 1 ? throw new MongoException("transient write failure") : _exports.UpdateAllMatched(filter, update)
            );
        _gate.Setup(x => x.Open()).Callback(() => _opened.TrySetResult());
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task RecoveryRetriedAfterAFailedWrite_LeavesEveryInterruptedRunFullyTerminalAndFinishedRunsUntouched()
    {
        await _exports.Add(new DomainGameDataExport { RunId = "interrupted", Status = GameDataExportStatus.Running });
        await _exports.Add(new DomainGameDataExport { RunId = "finished", Status = GameDataExportStatus.Success });

        var recovery = new SyntheticRunRecoveryStartup(_gate.Object, _failingOnce.Object, Mock.Of<IUksfLogger>(), 20);
        await recovery.StartAsync(CancellationToken.None);
        await _opened.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await recovery.StopAsync(CancellationToken.None);

        var interrupted = _exports.FindFirst(x => x.RunId == "interrupted");
        interrupted.Status.Should().Be(GameDataExportStatus.FailedLaunch);
        interrupted.CompletedAt.Should().NotBeNull();
        interrupted.FailureDetail.Should().Be("API restart while running.");
        var finished = _exports.FindFirst(x => x.RunId == "finished");
        finished.Status.Should().Be(GameDataExportStatus.Success);
        finished.CompletedAt.Should().BeNull();
    }
}
