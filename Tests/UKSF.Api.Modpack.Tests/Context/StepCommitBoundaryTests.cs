using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.EventHandlers;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using UKSF.Api.Modpack.Signalr.Clients;
using UKSF.Api.Modpack.Signalr.Hubs;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Modpack.Tests.Context;

public sealed class StepCommitBoundaryTests : IDisposable
{
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly IMongoDatabase _database;
    private readonly HoldingBus _bus = new();
    private readonly Mock<IModpackClient> _client = new();
    private readonly BuildsContext _context;
    private readonly TaskCompletionSource<ModpackBuildStep> _sent = new();

    public StepCommitBoundaryTests()
    {
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"builds-{ObjectId.GenerateNewId()}");
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState(It.IsAny<string>())).Returns(false);
        _context = new BuildsContext(new MongoCollectionFactory(_database), _bus, variables.Object);
        var clients = new Mock<IHubClients<IModpackClient>>();
        var hub = new Mock<IHubContext<ModpackHub, IModpackClient>>();
        hub.Setup(x => x.Clients).Returns(clients.Object);
        clients.Setup(x => x.Group(It.IsAny<string>())).Returns(_client.Object);
        _client.Setup(x => x.ReceiveBuildStep(It.IsAny<ModpackBuildStep>()))
               .Callback<ModpackBuildStep>(step => _sent.TrySetResult(step))
               .Returns(Task.CompletedTask);
        new BuildsEventHandler(_bus, hub.Object, new Mock<IUksfLogger>().Object).Init();
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task A_stale_writer_cannot_overwrite_the_winning_step_or_publish_another_body_at_its_revision()
    {
        var stored = await Seed(5, "base");
        var runner = Copy(stored.Steps[0]);
        runner.Logs = [new ModpackBuildStepLogItem { Text = "runner won" }];
        var cleanup = Copy(stored.Steps[0]);
        cleanup.Running = false;
        cleanup.Finished = true;
        cleanup.Logs = [new ModpackBuildStepLogItem { Text = "cleanup won" }];
        await Task.WhenAll(_context.Update(Build(stored.Id, runner), runner), _context.Update(Build(stored.Id, cleanup), cleanup));

        var published = _bus.Held.Select(item => item.Data).OfType<ModpackBuildStepEventData>().Where(item => item.BuildStep.Revision == 6).ToList();
        var bodies = published.Select(item => item.BuildStep.Logs[0].Text).Distinct().ToList();
        bodies.Should().HaveCount(1, $"revision 6 published conflicting logs: {string.Join(" | ", bodies)}");
        (await StoredText(stored.Id)).Should().Be(bodies.Single());
    }

    [Fact]
    public async Task A_delayed_step_event_keeps_the_committed_logs()
    {
        var stored = await Seed(5, "inline 2/10");
        var step = Copy(stored.Steps[0]);
        await _context.Update(Build(stored.Id, step), step);
        step.Logs = [new ModpackBuildStepLogItem { Text = "mutated tail" }];
        _bus.Release();
        var sent = await _sent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var committed = await StoredText(stored.Id);
        sent.Logs[0].Text.Should().Be(committed, $"delayed event log '{sent.Logs[0].Text}' must match committed log '{committed}'");
        sent.Revision.Should().Be(await StoredRevision(stored.Id));
    }

    [Fact]
    public async Task A_step_with_no_stored_revision_can_still_be_committed()
    {
        var stored = await Seed(0, "legacy");
        await _database.GetCollection<BsonDocument>("modpackBuilds")
                       .UpdateOneAsync(
                           Builders<BsonDocument>.Filter.Eq("_id", ObjectId.Parse(stored.Id)),
                           Builders<BsonDocument>.Update.Unset("steps.0.revision").Unset("Steps.0.Revision")
                       );
        var step = Copy(stored.Steps[0]);
        step.Revision = 0;
        step.Logs = [new ModpackBuildStepLogItem { Text = "legacy accepted" }];
        await _context.Update(Build(stored.Id, step), step);
        (await StoredText(stored.Id)).Should().Be("legacy accepted");
        (await StoredRevision(stored.Id)).Should().Be(1);
    }

    [Fact]
    public async Task Interrupted_cleanup_cancels_the_step_that_won_the_revision()
    {
        var stored = await Seed(5, "base");
        var winner = Copy(stored.Steps[0]);
        winner.Logs = [new ModpackBuildStepLogItem { Text = "runner won" }];
        await _context.Update(Build(stored.Id, winner), winner);
        await InterruptedBuildCleanup.Cancel(_context, stored);
        var storedStep = await StoredStep(stored.Id);
        var logs = storedStep.TryGetValue("logs", out var camelLogs) ? camelLogs : storedStep["Logs"];
        logs.AsBsonArray.Select(item => item.AsBsonDocument.TryGetValue("text", out var text) ? text.AsString : item.AsBsonDocument["Text"].AsString)
            .Should()
            .Contain("Build was interrupted");
        var running = storedStep.TryGetValue("running", out var camelRunning) ? camelRunning : storedStep["Running"];
        running.AsBoolean.Should().BeFalse();
    }

    [Fact]
    public async Task Interrupted_cleanup_does_not_finish_a_build_while_its_committed_step_is_still_running()
    {
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState(It.IsAny<string>())).Returns(true);
        var context = new BuildsContext(new MongoCollectionFactory(_database), new Mock<IEventBus>().Object, variables.Object);
        var build = new DomainModpackBuild
        {
            Id = ObjectId.GenerateNewId().ToString(),
            BuildNumber = 9,
            Running = true,
            Steps =
            [
                new ModpackBuildStep("Build UKSF")
                {
                    Index = 0,
                    Revision = 5,
                    Running = true,
                    Logs = [new ModpackBuildStepLogItem { Text = "cached" }]
                }
            ]
        };
        await context.Add(build);
        var collection = _database.GetCollection<DomainModpackBuild>("modpackBuilds");
        var committed = await collection.Find(x => x.Id == build.Id).FirstAsync();
        committed.Steps[0].Revision = 8;
        committed.Steps[0].Running = true;
        committed.Steps[0].Logs = [new ModpackBuildStepLogItem { Text = "committed" }];
        await collection.ReplaceOneAsync(x => x.Id == build.Id, committed);
        context.GetSingle(build.Id).Steps[0].Running = false;

        await Service(context).CancelInterruptedBuilds();

        var stored = await StoredStep(build.Id);
        var running = Flag(stored, "running", "Running");
        var finished = Flag(await StoredDocument(build.Id), "finished", "Finished");
        (finished && running).Should().BeFalse($"cleanup finished the build while committed step running={running}, logs={string.Join(" | ", Logs(stored))}");
        running.Should().BeFalse("cleanup must cancel the committed running step, not the cached copy the runner already marked idle");
        finished.Should().BeTrue("a committed step that is no longer running can be finished");
        Logs(stored).Should().Contain("committed").And.Contain("Build was interrupted");
    }

    [Fact]
    public async Task Interrupted_cleanup_does_not_finish_when_every_step_update_is_stale()
    {
        var stored = await Seed(5, "stuck");
        stored.Running = true;
        await _context.Update(stored, Builders<DomainModpackBuild>.Update.Set(x => x.Running, true));
        var collection = _database.GetCollection<DomainModpackBuild>("modpackBuilds");
        var committed = await collection.Find(x => x.Id == stored.Id).FirstAsync();
        committed.Steps[0].Index = 9;
        await collection.ReplaceOneAsync(x => x.Id == stored.Id, committed);

        await Service(_context).CancelInterruptedBuilds();

        var step = await StoredStep(stored.Id);
        var running = Flag(step, "running", "Running");
        var finished = Flag(await StoredDocument(stored.Id), "finished", "Finished");
        finished.Should().BeFalse($"step still running={running}; cleanup gave up on stale updates and still finished the build");
        running.Should().BeTrue();
    }

    [Fact]
    public async Task A_superseded_runner_cannot_publish_its_stale_step()
    {
        var stored = await Seed(5, "base");
        var winner = Copy(stored.Steps[0]);
        winner.Logs = [new ModpackBuildStepLogItem { Text = "winner" }];
        await _context.Update(Build(stored.Id, winner), winner);
        var runner = Copy(stored.Steps[0]);
        runner.Logs = [new ModpackBuildStepLogItem { Text = "stale runner" }];
        var build = Build(stored.Id, runner);
        var service = Service(_context);
        await service.UpdateBuildStep(build, runner);
        await service.UpdateBuild(build, Builders<DomainModpackBuild>.Update.Set(x => x.Version, "published"));

        var published = _bus.Held.Select(item => item.Data)
                            .OfType<ModpackBuildEventData>()
                            .SelectMany(item => item.Build.Steps.SelectMany(step => step.Logs.Select(log => log.Text)))
                            .ToList();
        published.Should().NotContain("stale runner", $"superseded runner published stale logs: {string.Join(" | ", published)}");
        _bus.Held.Select(item => item.Data).OfType<ModpackBuildStepEventData>().Select(item => item.BuildStep.Logs[0].Text).Should().NotContain("stale runner");
        (await StoredText(stored.Id)).Should().Be("winner");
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

    private async Task<DomainModpackBuild> Seed(long revision, string text)
    {
        var step = new ModpackBuildStep("Build UKSF")
        {
            Index = 0,
            Revision = revision,
            Running = true,
            Logs = [new ModpackBuildStepLogItem { Text = text }]
        };
        var build = Build(ObjectId.GenerateNewId().ToString(), step);
        build.BuildNumber = 9;
        await _context.Add(build);
        return build;
    }

    private static DomainModpackBuild Build(string id, ModpackBuildStep step) => new() { Id = id, Steps = [Copy(step)] };

    private static ModpackBuildStep Copy(ModpackBuildStep step) =>
        new(step.Name)
        {
            Index = step.Index,
            Revision = step.Revision,
            Running = step.Running,
            Finished = step.Finished,
            BuildResult = step.BuildResult,
            StartTime = step.StartTime,
            EndTime = step.EndTime,
            Logs = step.Logs.Select(item => new ModpackBuildStepLogItem { Text = item.Text, Colour = item.Colour }).ToList()
        };

    private async Task<string> StoredText(string id)
    {
        var stored = await StoredStep(id);
        var logs = stored.TryGetValue("logs", out var camelLogs) ? camelLogs : stored["Logs"];
        var item = logs.AsBsonArray[0].AsBsonDocument;
        return item.TryGetValue("text", out var camelText) ? camelText.AsString : item["Text"].AsString;
    }

    private async Task<long> StoredRevision(string id)
    {
        var stored = await StoredStep(id);
        return stored.TryGetValue("revision", out var camel) ? camel.ToInt64() :
            stored.TryGetValue("Revision", out var pascal)   ? pascal.ToInt64() : 0;
    }

    private async Task<BsonDocument> StoredDocument(string id) =>
        await _database.GetCollection<BsonDocument>("modpackBuilds").Find(Builders<BsonDocument>.Filter.Eq("_id", ObjectId.Parse(id))).FirstAsync();

    private async Task<BsonDocument> StoredStep(string id)
    {
        var document = await StoredDocument(id);
        var steps = document.TryGetValue("steps", out var camelSteps) ? camelSteps : document["Steps"];
        return steps.AsBsonArray[0].AsBsonDocument;
    }

    private static bool Flag(BsonDocument document, string camel, string pascal) =>
        document.TryGetValue(camel, out var camelValue) ? camelValue.AsBoolean : document[pascal].AsBoolean;

    private static List<string> Logs(BsonDocument step)
    {
        var logs = step.TryGetValue("logs", out var camelLogs) ? camelLogs : step["Logs"];
        return logs.AsBsonArray.Select(item => item.AsBsonDocument.TryGetValue("text", out var text) ? text.AsString : item.AsBsonDocument["Text"].AsString)
                   .ToList();
    }

    private sealed class HoldingBus : IEventBus
    {
        private readonly System.Reactive.Subjects.Subject<EventModel> _live = new();
        public List<EventModel> Held { get; } = [];
        public void Send(EventModel eventModel) => Held.Add(eventModel);
        public void Send(EventData data, string eventSource) => Send(new EventModel(EventType.None, data, eventSource));
        public IObservable<EventModel> AsObservable() => _live;

        public void Release()
        {
            foreach (var model in Held.ToArray()) _live.OnNext(model);
        }
    }
}
