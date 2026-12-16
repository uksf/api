using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.BuildProcess.Steps;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using UKSF.Api.Modpack.Signalr.Clients;
using UKSF.Api.Modpack.Signalr.Hubs;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Modpack.Tests.Services;

public sealed class BuildCleanupOwnershipTests : IDisposable
{
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly IMongoDatabase _database;
    private readonly BuildsContext _context;
    private readonly BuildsService _builds;
    private readonly Mock<IBuildStepService> _steps = new();
    private readonly Mock<IUksfLogger> _logger = new();

    public BuildCleanupOwnershipTests()
    {
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"cleanup-{ObjectId.GenerateNewId()}");
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState(It.IsAny<string>())).Returns(true);
        _context = new BuildsContext(new MongoCollectionFactory(_database), new Mock<IEventBus>().Object, variables.Object);
        _steps.Setup(x => x.GetSteps(It.IsAny<GameEnvironment>())).Returns(() => [new ModpackBuildStep("Main") { Index = 0 }]);
        _builds = new BuildsService(
            _context,
            _steps.Object,
            new Mock<IAccountContext>().Object,
            new Mock<IHttpContextService>().Object,
            new Mock<IBuildProcessTracker>().Object,
            _logger.Object
        );
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task Emergency_cleanup_lets_a_live_runner_write_its_own_cancellation()
    {
        var live = await Seed(running: false, finished: false);
        var orphan = await Seed(running: true, finished: false);
        var step = new GatedStep();
        _steps.Setup(x => x.ResolveBuildStep("Main")).Returns(step);
        var processor = new BuildProcessorService(new Mock<IServiceProvider>().Object, _steps.Object, _builds, _logger.Object);
        var queue = new BuildQueueService(processor, _logger.Object, 1);
        queue.QueueBuild(live);
        await step.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var result = await Modpack(queue).EmergencyCleanupStuckBuilds();
        await step.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await WaitFinished(live.Id);

        result.BuildsCancelled.Should().Be(1, $"only orphan {orphan.Id} has no live runner");
        (await Stored(orphan.Id)).BuildResult.Should().Be(ModpackBuildResult.Cancelled);
        var stored = await Stored(live.Id);
        stored.BuildResult.Should().Be(ModpackBuildResult.Cancelled, $"{live.Id} finished as {stored.BuildResult}");
        stored.Steps[0].Logs.Should().NotContain(x => x.Text == "Build was interrupted", "cleanup must not finalise a live runner's step");
        stored.Steps[0].BuildResult.Should().Be(ModpackBuildResult.Cancelled);

        await _builds.FailBuild(live);
        await _builds.SucceedBuild(live);
        (await Stored(live.Id)).BuildResult.Should().Be(ModpackBuildResult.Cancelled, $"a stale terminal write replaced {live.Id}");
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("terminal")]
    [InlineData("step-running")]
    public async Task Cancelling_a_queued_build_that_cannot_finish_is_a_conflict(string state)
    {
        var build = await Seed(running: false, finished: state == "terminal", stepRunning: state == "step-running");
        if (state == "deleted")
        {
            await _database.GetCollection<DomainModpackBuild>("modpackBuilds").DeleteOneAsync(x => x.Id == build.Id);
            _context.Refresh();
        }

        var queue = new Mock<IBuildQueueService>();
        queue.Setup(x => x.CancelQueued(build.Id)).Returns(true);

        var act = () => Modpack(queue.Object).CancelBuild(build);

        var error = await act.Should().ThrowAsync<UksfException>($"{state} cancel of {build.Id} must be a defined API result");
        error.Which.StatusCode.Should().Be(409, error.Which.Message);
        _logger.Verify(x => x.LogAudit(It.Is<string>(m => m.EndsWith(" cancelled")), It.IsAny<string>()), Times.Never);
        _logger.Verify(x => x.LogAudit(It.Is<string>(m => m.Contains("could not be cancelled")), It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task Cancelling_a_queued_build_finishes_it_and_audits_the_cancel()
    {
        var build = await Seed(running: false, finished: false);
        var queue = new Mock<IBuildQueueService>();
        queue.Setup(x => x.CancelQueued(build.Id)).Returns(true);

        await Modpack(queue.Object).CancelBuild(build);

        (await Stored(build.Id)).BuildResult.Should().Be(ModpackBuildResult.Cancelled);
        _logger.Verify(x => x.LogAudit(It.Is<string>(m => m.EndsWith(" cancelled")), It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task Rebuild_and_release_leave_the_original_commit_unchanged()
    {
        var original = await Seed(running: false, finished: true, environment: GameEnvironment.Rc);

        var heldOriginal = _context.GetSingle(original.Id);

        var rebuild = await _builds.CreateRebuild(original, "new-sha");
        var heldRebuild = _context.GetSingle(rebuild.Id);
        var release = await _builds.CreateReleaseBuild(original.Version);

        foreach (var view in new[] { heldOriginal, await Stored(original.Id) })
        {
            view.Commit.After.Should().Be("original-sha", $"{original.Id} commit was shared with rebuild {rebuild.Id}");
            view.Commit.Message.Should().Be("original message", $"{original.Id} commit was shared with rebuild {rebuild.Id}");
        }

        heldRebuild.Commit.Message.Should().Be("Rebuild of #3", $"{rebuild.Id} commit was shared with release {release.Id}");
        rebuild.Commit.After.Should().Be("new-sha");
        release.Commit.Message.Should().Be("Release deployment (no content changes)");
    }

    [Fact]
    public async Task A_cancel_during_queue_handoff_is_not_lost()
    {
        var build = await Seed(running: false, finished: false);
        var processor = new Mock<IBuildProcessorService>();
        var processed = new List<(string Id, bool Cancelled)>();
        processor.Setup(x => x.ProcessBuildWithErrorHandling(It.IsAny<DomainModpackBuild>(), It.IsAny<CancellationTokenSource>()))
                 .Callback<DomainModpackBuild, CancellationTokenSource>((b, cts) => processed.Add((b.Id, cts.IsCancellationRequested)))
                 .Returns(Task.CompletedTask);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new Mock<IUksfLogger>();
        BuildQueueService queue = null;
        logger.Setup(x => x.LogInfo(It.Is<string>(m => m.StartsWith("Handing off queued build"))))
              .Callback(() =>
                  {
                      if (!queue.CancelQueued(build.Id))
                      {
                          queue.CancelRunning(build.Id);
                      }

                      gate.TrySetResult();
                  }
              );
        queue = new BuildQueueService(processor.Object, logger.Object, 1);

        queue.QueueBuild(build);
        await gate.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(200);

        processed.Where(x => !x.Cancelled).Should().BeEmpty($"{build.Id} started with a live token after it was cancelled");
    }

    private ModpackService Modpack(IBuildQueueService queue) =>
        new(
            new Mock<IReleasesContext>().Object,
            _context,
            new Mock<IReleaseService>().Object,
            _builds,
            queue,
            new Mock<IGithubService>().Object,
            new Mock<IVersionService>().Object,
            new Mock<IVariablesService>().Object,
            new Mock<IHubContext<ModpackHub, IModpackClient>>().Object,
            new Mock<IHttpContextService>().Object,
            new Mock<IGitService>().Object,
            new Mock<IWorkshopModsService>().Object,
            _logger.Object
        );

    private async Task<DomainModpackBuild> Seed(
        bool running,
        bool finished,
        bool stepRunning = false,
        GameEnvironment environment = GameEnvironment.Development
    )
    {
        var build = new DomainModpackBuild
        {
            Version = "5.0.0",
            BuildNumber = 3,
            Environment = environment,
            Running = running,
            Finished = finished,
            BuildResult = finished ? ModpackBuildResult.Success : ModpackBuildResult.None,
            Commit = new GithubCommit
            {
                After = "original-sha",
                Message = "original message",
                Branch = "None"
            },
            EnvironmentVariables = new Dictionary<string, object> { ["configuration"] = "development" },
            Steps = [new ModpackBuildStep("Main") { Index = 0, Running = running || stepRunning }]
        };
        await _context.Add(build);
        return build;
    }

    private async Task<DomainModpackBuild> Stored(string id) =>
        await _database.GetCollection<DomainModpackBuild>("modpackBuilds").Find(x => x.Id == id).FirstAsync();

    private async Task WaitFinished(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!(await Stored(id)).Finished)
        {
            DateTime.UtcNow.Should().BeBefore(deadline, $"{id} was never finished by its runner");
            await Task.Delay(50);
        }
    }

    private sealed class GatedStep : IBuildStep
    {
        private ModpackBuildStep _step;
        private Func<Task> _commit;
        private CancellationTokenSource _token;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Init(
            IServiceProvider serviceProvider,
            IUksfLogger logger,
            DomainModpackBuild modpackBuild,
            ModpackBuildStep modpackBuildStep,
            Func<UpdateDefinition<DomainModpackBuild>, Task> buildUpdatedCallback,
            Func<Task> stepUpdatedCallback,
            CancellationTokenSource cancellationTokenSource
        )
        {
            _step = modpackBuildStep;
            _commit = stepUpdatedCallback;
            _token = cancellationTokenSource;
        }

        public Task Start()
        {
            _step.Running = true;
            return _commit();
        }

        public bool CheckGuards() => true;
        public Task Setup() => Task.CompletedTask;

        public async Task Process()
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, _token.Token);
        }

        public Task Succeed() => Finish(ModpackBuildResult.Success);
        public Task Fail(Exception exception) => Finish(ModpackBuildResult.Failed);

        public async Task Cancel()
        {
            await Finish(ModpackBuildResult.Cancelled);
            Cancelled.TrySetResult();
        }

        public void Warning(string message) { }
        public Task Skip() => Finish(ModpackBuildResult.Skipped);

        private Task Finish(ModpackBuildResult result)
        {
            _step.Running = false;
            _step.Finished = true;
            _step.BuildResult = result;
            return _commit();
        }
    }
}
