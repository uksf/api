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
    private readonly DevRunsContext _devRuns;
    private readonly Mock<IDevRunsContext> _failingOnceDevRuns = new();
    private readonly GameDataExportsContext _exports;
    private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Mock<IArmaSyntheticLaunchGate> _gate = new();

    public SyntheticRunRecoveryMongoTests()
    {
        var database = new MongoClient(_runner.ConnectionString).GetDatabase($"recovery-{ObjectId.GenerateNewId()}");
        var collections = new MongoCollectionFactory(database);
        _devRuns = new DevRunsContext(collections, Mock.Of<IEventBus>(), database);
        _exports = new GameDataExportsContext(collections, Mock.Of<IEventBus>(), database);
        var writes = 0;
        _failingOnceDevRuns.Setup(x => x.UpdateAllMatched(It.IsAny<Expression<Func<DomainDevRun, bool>>>(), It.IsAny<UpdateDefinition<DomainDevRun>>()))
                           .Returns<Expression<Func<DomainDevRun, bool>>, UpdateDefinition<DomainDevRun>>((filter, update) =>
                               ++writes == 1 ? throw new MongoException("transient write failure") : _devRuns.UpdateAllMatched(filter, update)
                           );
        _gate.Setup(x => x.Open()).Callback(() => _opened.TrySetResult());
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task RecoveryRetriedAfterAFailedWrite_LeavesEveryInterruptedRunFullyTerminalAndFinishedRunsUntouched()
    {
        await _devRuns.Add(new DomainDevRun { RunId = "interrupted", Status = DevRunStatus.Running });
        await _devRuns.Add(new DomainDevRun { RunId = "finished", Status = DevRunStatus.Success });
        await _exports.Add(new DomainGameDataExport { RunId = "export", Status = GameDataExportStatus.Running });

        var recovery = new SyntheticRunRecoveryStartup(_gate.Object, _failingOnceDevRuns.Object, _exports, Mock.Of<IUksfLogger>(), 20);
        await recovery.StartAsync(CancellationToken.None);
        await _opened.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await recovery.StopAsync(CancellationToken.None);

        var interrupted = _devRuns.FindFirst(x => x.RunId == "interrupted");
        interrupted.Status.Should().Be(DevRunStatus.FailedLaunch);
        interrupted.CompletedAt.Should().NotBeNull();
        interrupted.FailureDetail.Should().Be("API restart while running.");
        var finished = _devRuns.FindFirst(x => x.RunId == "finished");
        finished.Status.Should().Be(DevRunStatus.Success);
        finished.CompletedAt.Should().BeNull();
        var export = _exports.FindFirst(x => x.RunId == "export");
        export.Status.Should().Be(GameDataExportStatus.FailedLaunch);
        export.CompletedAt.Should().NotBeNull();
        export.FailureDetail.Should().Be("API restart while running.");
    }
}
