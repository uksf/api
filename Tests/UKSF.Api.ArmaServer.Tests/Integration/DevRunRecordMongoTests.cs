using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed partial class DevRunRecordMongoTests : IDisposable
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly DevRunsContext _stored;
    private readonly Mock<IDevRunsContext> _context = new();
    private readonly Mock<IDevRunLauncher> _launcher = new();
    private readonly Mock<IArmaSyntheticLaunchGate> _gate = new();
    private readonly Mock<IProcessUtilities> _processes = new();
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Func<Task> _beforeFirstConditionalWrite = () => Task.CompletedTask;
    private int _conditionalWrites;

    public DevRunRecordMongoTests()
    {
        var settings = MongoClientSettings.FromConnectionString(_runner.ConnectionString);
        settings.ClusterConfigurator = cluster => cluster.Subscribe<CommandSucceededEvent>(OnCommandSucceeded);
        var database = new MongoClient(settings).GetDatabase($"devruns-{ObjectId.GenerateNewId()}");
        _stored = new DevRunsContext(new MongoCollectionFactory(database), Mock.Of<IEventBus>(), database);
        _context.Setup(x => x.Add(It.IsAny<DomainDevRun>())).Returns<DomainDevRun>(record => _stored.Add(record));
        _context.Setup(x => x.FindFirst(It.IsAny<Expression<Func<DomainDevRun, bool>>>(), null))
                .Returns<Expression<Func<DomainDevRun, bool>>, Expression<Func<DomainDevRun, object>>>((filter, _) => _stored.FindFirst(filter));
        _context.Setup(x => x.UpdateIfMatched(It.IsAny<Expression<Func<DomainDevRun, bool>>>(), It.IsAny<UpdateDefinition<DomainDevRun>>()))
                .Returns<Expression<Func<DomainDevRun, bool>>, UpdateDefinition<DomainDevRun>>(async (filter, update) =>
                    {
                        if (Interlocked.Increment(ref _conditionalWrites) == 1) await _beforeFirstConditionalWrite();
                        return await _stored.UpdateIfMatched(filter, update);
                    }
                );
        _context.Setup(x => x.StatusOf(It.IsAny<string>())).Returns<string>(runId => _stored.StatusOf(runId));
        _launcher.Setup(x => x.CleanUpPreviousRuns()).Returns([]);
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), null, 0, null))
                 .Returns(new SyntheticLaunchResult(TestProcess.Launched(4321), "profile", "mission"));
        _gate.Setup(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<Action>()))
             .Returns((string _, Action launch) =>
                 {
                     launch();
                     return SyntheticAdmission.Acquired;
                 }
             );
        _gate.Setup(x => x.Release(It.IsAny<string>())).Callback(() => _released.TrySetResult());
        var live = TestProcess.Sight(TestProcess.Launched(4321).Tracked);
        _processes.Setup(x => x.FindProcessById(4321)).Callback(() => live.Exit(4321)).Returns((System.Diagnostics.Process)null);
    }

    public void Dispose()
    {
        _runner.Dispose();
        _results.Dispose();
    }

    private DevRunService Service(long logBytesMax = 8 * 1_048_576) =>
        new(_launcher.Object, _context.Object, _processes.Object, _gate.Object, Mock.Of<IVariablesService>(), Mock.Of<IUksfLogger>(), 20, 60)
        {
            LogBytesMax = logBytesMax
        };

    private DomainDevRun Stored(string runId) => _stored.FindFirst(x => x.RunId == runId);

    private async Task<string> Running(DevRunService service, string result = null)
    {
        var runId = service.Trigger("diag_log 1;", [], null).RunId;
        if (result is not null) await service.AppendResultAsync(runId, result);
        return runId;
    }

    [Fact]
    public async Task LaunchThatThrows_MarksTheInsertedRecordFailedWithTheError()
    {
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), null, 0, null))
                 .Throws(new InvalidOperationException("server executable missing"));

        var act = () => Service().Trigger("diag_log 1;", [], null);

        act.Should().Throw<InvalidOperationException>();
        await _released.Task.WaitAsync(Bound);
        var record = _stored.Get().Single();
        record.Status.Should().Be(DevRunStatus.FailedLaunch);
        record.FailureDetail.Should().Be("server executable missing");
        record.CompletedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task LaunchWithMissingMods_MarksTheInsertedRecordFailedWithTheError()
    {
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), null, 0, null))
                 .Throws(new InvalidModPathException(["/missing/@mod"]));

        var result = Service().Trigger("diag_log 1;", ["/missing/@mod"], null);

        result.Outcome.Should().Be(DevRunTriggerOutcome.BadModPaths);
        await _released.Task.WaitAsync(Bound);
        var record = Stored(result.RunId);
        record.Status.Should().Be(DevRunStatus.FailedLaunch);
        record.FailureDetail.Should().Be(new InvalidModPathException(["/missing/@mod"]).Message);
    }

    [Theory]
    [InlineData("{\"ok\":true}")]
    [InlineData("")]
    public async Task FinishAfterAStoredResult_IsSuccess(string result)
    {
        var service = Service();
        var runId = await Running(service, result);

        await service.FinishAsync(runId);

        var record = Stored(runId);
        record.Status.Should().Be(DevRunStatus.Success);
        record.FailureDetail.Should().BeNull();
        record.CompletedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task FinishWithoutAStoredResult_IsANoOutputFailure()
    {
        var service = Service();
        var runId = await Running(service);

        await service.FinishAsync(runId);

        var record = Stored(runId);
        record.Status.Should().Be(DevRunStatus.FailedNoOutput);
        record.FailureDetail.Should().Be("Run finished without a stored result.");
    }

    [Fact]
    public async Task FinishWithAFailureReason_RecordsThatReason()
    {
        var service = Service();
        var runId = await Running(service, "{}");

        await service.FinishAsync(runId, "result upload returned 500");

        var record = Stored(runId);
        record.Status.Should().Be(DevRunStatus.FailedNoOutput);
        record.FailureDetail.Should().Be("result upload returned 500");
    }

    [Fact]
    public async Task TimeoutWrittenBeforeFinish_StaysATimeout()
    {
        var service = Service();
        var runId = service.Trigger("diag_log 1;", [], 0).RunId;
        await _released.Task.WaitAsync(Bound);

        await service.AppendResultAsync(runId, "{}");
        await service.FinishAsync(runId);

        var record = Stored(runId);
        record.Status.Should().Be(DevRunStatus.FailedTimeout);
        record.FailureDetail.Should().Be("Dev run did not complete within 0 s.");
    }

    [Fact]
    public async Task FinishWrittenBeforeAPendingTimeout_StaysASuccess()
    {
        var timeoutReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _beforeFirstConditionalWrite = async () =>
        {
            timeoutReached.TrySetResult();
            await finished.Task;
        };
        var service = Service();
        var runId = service.Trigger("diag_log 1;", [], 0).RunId;
        await timeoutReached.Task.WaitAsync(Bound);

        await service.AppendResultAsync(runId, "{}");
        await service.FinishAsync(runId);
        finished.SetResult();
        await _released.Task.WaitAsync(Bound);

        var record = Stored(runId);
        record.Status.Should().Be(DevRunStatus.Success);
        record.FailureDetail.Should().BeNull();
    }

    [Fact]
    public async Task LogLines_AppendInOrderUntilTheByteBound_ThenMarkTruncated()
    {
        var service = Service(logBytesMax: 3 * (64 + 6));
        var runId = await Running(service);

        foreach (var line in new[] { "line-1", "line-2", "line-3", "line-4", "line-5" }) await service.AppendLogAsync(runId, line);

        var record = Stored(runId);
        record.Logs.Select(x => x.Line).Should().Equal("line-1", "line-2", "line-3");
        record.LogBytes.Should().Be(3 * (64 + 6));
        record.LogsTruncated.Should().BeTrue();
    }

    [Fact]
    public async Task LogLineOverTheLineCap_IsCut()
    {
        var service = Service();
        var runId = await Running(service);

        await service.AppendLogAsync(runId, new string('x', 5000));

        var line = Stored(runId).Logs.Single().Line;
        line.Should().Be(new string('x', 4090) + "[...]");
    }

    [Fact]
    public async Task GetStatus_ReturnsThePreviewOfTheStoredResult()
    {
        var service = Service();
        var runId = await Running(service, new string('r', 500));

        var status = service.GetStatus(runId);

        status.Status.Should().Be(DevRunStatus.Running);
        status.ResultPreview.Should().Be(new string('r', 256));
        service.GetStatus(await Running(service, "short")).ResultPreview.Should().Be("short");
        service.GetStatus(await Running(service)).ResultPreview.Should().BeNull();
        service.GetStatus("missing").Should().BeNull();
    }
}
