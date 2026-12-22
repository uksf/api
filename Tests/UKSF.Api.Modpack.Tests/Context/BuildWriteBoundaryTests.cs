using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.BuildProcess.Steps;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Modpack.Tests.Context;

public sealed class BuildWriteBoundaryTests : IDisposable
{
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly IMongoDatabase _database;
    private readonly RecordingBus _bus = new();
    private readonly BuildsContext _context;
    private readonly BuildsService _service;

    public BuildWriteBoundaryTests()
    {
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"builds-{ObjectId.GenerateNewId()}");
        _context = Context(new MongoCollectionFactory(_database));
        _service = Service(_context);
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task A_rejected_finish_is_visible_to_its_caller()
    {
        var build = await Seed(_context, running: true);
        var finished = await _service.SucceedBuild(build);

        finished.Should().Be(BuildFinishOutcome.Blocked, $"{build.Id} finish was rejected and the caller was not told");
        Flag(await Stored(build.Id), "finished", "Finished").Should().BeFalse($"{build.Id} was finished by a rejected write");
    }

    [Fact]
    public async Task A_stale_start_cannot_mark_a_finished_build_running()
    {
        var build = await Seed(_context, running: false);
        await _service.SucceedBuild(build);

        try
        {
            await _service.SetBuildRunning(build);
        }
        catch (InvalidOperationException error) when (error.Message.Contains(build.Id)) { }

        var stored = await Stored(build.Id);
        var running = Flag(stored, "running", "Running");
        var finished = Flag(stored, "finished", "Finished");
        (finished && running).Should().BeFalse($"{build.Id} published finished={finished} running={running}");
        running.Should().BeFalse();
        finished.Should().BeTrue();
        _bus.Sent.Select(item => item.Data)
            .OfType<ModpackBuildEventData>()
            .Should()
            .NotContain(item => item.Build.Finished && item.Build.Running, $"{build.Id} emitted a finished build that was still running");
    }

    [Fact]
    public async Task A_held_environment_write_cannot_land_after_finish()
    {
        var gate = new BuildWriteGate(_database);
        var context = Context(new SingleCollectionFactory(gate));
        var service = Service(context);
        var build = await Seed(context, running: false);
        gate.HoldFirstWrite();
        var leaked = new Dictionary<string, object> { ["configuration"] = "development", ["leaked"] = "after-finish" };
        var write = service.UpdateBuild(build, Builders<DomainModpackBuild>.Update.Set(x => x.EnvironmentVariables, leaked));
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await service.SucceedBuild(build);
        gate.Release.TrySetResult();
        var rejected = () => write;
        await rejected.Should().ThrowAsync<InvalidOperationException>().Where(error => error.Message.Contains(build.Id));

        var stored = await Stored(build.Id);
        var variables = Variables(stored);
        variables.Should().NotContain("leaked", $"{build.Id} accepted an environment write after finish: {string.Join(",", variables)}");
        variables.Should().Contain("configuration");
        _bus.Sent.Select(item => item.Data)
            .OfType<ModpackBuildEventData>()
            .SelectMany(item => item.Build.EnvironmentVariables?.Keys.ToArray() ?? Array.Empty<string>())
            .Should()
            .NotContain("leaked", $"{build.Id} published the late environment dictionary");
    }

    [Fact]
    public async Task An_already_cancelled_queue_item_does_not_start()
    {
        var blocker = await Seed(_context, running: false);
        var cancelled = await Seed(_context, running: false);
        var sentinel = await Seed(_context, running: false);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var passed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<string>();
        var processor = new Mock<IBuildProcessorService>();
        processor.Setup(x => x.ProcessBuildWithErrorHandling(It.IsAny<DomainModpackBuild>(), It.IsAny<CancellationTokenSource>()))
                 .Returns<DomainModpackBuild, CancellationTokenSource>(async (build, _) =>
                     {
                         seen.Add(build.Id);
                         if (build.Id == blocker.Id)
                         {
                             started.TrySetResult();
                             await release.Task;
                             return;
                         }

                         if (build.Id == cancelled.Id)
                         {
                             await _service.SetBuildRunning(build);
                             return;
                         }

                         passed.TrySetResult();
                     }
                 );
        var queue = new BuildQueueService(processor.Object, new Mock<IUksfLogger>().Object);
        queue.QueueBuild(blocker);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        queue.QueueBuild(cancelled);
        queue.CancelQueued(cancelled.Id).Should().BeTrue($"{cancelled.Id} was not waiting in the queue");
        queue.QueueBuild(sentinel);
        release.TrySetResult();
        await passed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        seen.Should().NotContain(cancelled.Id, $"{cancelled.Id} was started after CancelQueued removed it");
        Flag(await Stored(cancelled.Id), "running", "Running").Should().BeFalse($"{cancelled.Id} was written as running");
        _bus.Sent.Select(item => item.Data)
            .OfType<ModpackBuildEventData>()
            .Should()
            .NotContain(item => item.Build.Id == cancelled.Id && item.Build.Running, $"{cancelled.Id} published a running event");
    }

    private BuildsContext Context(IMongoCollectionFactory factory)
    {
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState(It.IsAny<string>())).Returns(false);
        return new BuildsContext(factory, _bus, variables.Object);
    }

    private static BuildsService Service(IBuildsContext context) =>
        new(
            context,
            new Mock<IBuildStepService>().Object,
            new Mock<IAccountContext>().Object,
            new Mock<IHttpContextService>().Object,
            new Mock<IBuildProcessTracker>().Object,
            new Mock<IUksfLogger>().Object
        );

    private static async Task<DomainModpackBuild> Seed(IBuildsContext context, bool running)
    {
        var build = new DomainModpackBuild
        {
            BuildNumber = 9,
            Environment = GameEnvironment.Development,
            EnvironmentVariables = new Dictionary<string, object> { ["configuration"] = "development" },
            Steps = [new ModpackBuildStep("Build UKSF") { Index = 0, Running = running }]
        };
        await context.Add(build);
        return build;
    }

    private async Task<BsonDocument> Stored(string id) =>
        await _database.GetCollection<BsonDocument>("modpackBuilds").Find(Builders<BsonDocument>.Filter.Eq("_id", ObjectId.Parse(id))).FirstAsync();

    private static bool Flag(BsonDocument document, string camel, string pascal) =>
        document.TryGetValue(camel, out var camelValue) ? camelValue.AsBoolean : document[pascal].AsBoolean;

    private static List<string> Variables(BsonDocument document)
    {
        if (!document.TryGetValue("environmentVariables", out var camel) && !document.TryGetValue("EnvironmentVariables", out camel))
        {
            return [];
        }

        return camel.AsBsonDocument.Names.ToList();
    }

    private sealed class RecordingBus : IEventBus
    {
        private readonly System.Reactive.Subjects.Subject<EventModel> _live = new();
        public List<EventModel> Sent { get; } = [];
        public void Send(EventModel eventModel) => Sent.Add(eventModel);
        public void Send(EventData data, string eventSource) => Send(new EventModel(EventType.None, data, eventSource));
        public IObservable<EventModel> AsObservable() => _live;
    }
}
