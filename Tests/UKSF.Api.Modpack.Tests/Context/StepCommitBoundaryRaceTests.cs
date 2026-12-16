using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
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
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Modpack.Tests.Context;

public sealed class StepCommitBoundaryRaceTests : IDisposable
{
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly IMongoDatabase _database;
    private readonly Mock<IEventBus> _bus = new();
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly BuildsContext _context;

    public StepCommitBoundaryRaceTests()
    {
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"builds-{ObjectId.GenerateNewId()}");
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState(It.IsAny<string>())).Returns(false);
        _context = new BuildsContext(new MongoCollectionFactory(_database), _bus.Object, variables.Object);
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task Finish_does_not_commit_when_a_step_is_running_at_the_write()
    {
        var gate = new StepCommitBoundaryRaceGate(_database);
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState(It.IsAny<string>())).Returns(false);
        var context = new BuildsContext(new SingleCollectionFactory(gate), _bus.Object, variables.Object);
        var build = await Seed(context, running: false);
        gate.BuildId = build.Id;

        try
        {
            await Service(context, _logger.Object).SucceedBuild(build);
        }
        catch (BuildOwnershipLost error) when (error.BuildId == build.Id) { }

        var step = await StoredStep(build.Id);
        var running = Flag(step, "running", "Running");
        var finished = Flag(await StoredDocument(build.Id), "finished", "Finished");
        gate.SawFinishWrite.Should().BeTrue("finish must reach the write that can observe a step starting");
        (finished && running).Should()
                             .BeFalse($"finish committed while the step was running={running}, finished={finished}, logs={string.Join(" | ", Logs(step))}");
        finished.Should().BeFalse("a step that is running at the finish write must keep the build unfinished");
        running.Should().BeTrue("the finish write must observe the step that started running");
    }

    [Fact]
    public async Task A_finished_build_rejects_a_stale_step_restart()
    {
        var build = await Seed(_context, running: false);
        await Service(_context, _logger.Object).SucceedBuild(build);
        var revision = await StoredRevision(build.Id);
        var restart = Copy((await StoredTyped(build.Id)).Steps[0]);
        restart.Revision = revision;
        restart.Running = true;
        restart.Logs = [new ModpackBuildStepLogItem { Text = "restarted" }];

        var committed = await _context.Update(build, restart);

        var storedRevision = await StoredRevision(build.Id);
        var step = await StoredStep(build.Id);
        committed.Should()
                 .BeFalse(
                     $"stale restart committed={committed}, stored revision {storedRevision} (was {revision}), running={Flag(step, "running", "Running")}, logs={string.Join(" | ", Logs(step))}"
                 );
        storedRevision.Should().Be(revision, "a rejected restart must not publish a new step revision");
        Flag(step, "running", "Running").Should().BeFalse();
        restart.Revision.Should().Be(revision, "a rejected restart must not advance the writer's revision");
        Flag(await StoredDocument(build.Id), "finished", "Finished").Should().BeTrue();
    }

    [Fact]
    public async Task Exhausted_cleanup_retries_are_not_a_silent_success()
    {
        var build = await Seed(_context, running: true);
        build.Running = true;
        await _context.Update(build, Builders<DomainModpackBuild>.Update.Set(x => x.Running, true));
        var collection = _database.GetCollection<DomainModpackBuild>("modpackBuilds");
        var committed = await collection.Find(x => x.Id == build.Id).FirstAsync();
        committed.Steps[0].Index = 9;
        await collection.ReplaceOneAsync(x => x.Id == build.Id, committed);

        var cancelled = await Service(_context, _logger.Object).CancelInterruptedBuilds();

        var step = await StoredStep(build.Id);
        var running = Flag(step, "running", "Running");
        cancelled.Should().Be(0, $"step still running={running}; exhausted updates must not be counted as cancelled");
        Flag(await StoredDocument(build.Id), "finished", "Finished").Should().BeFalse($"step still running={running}");
        _logger.Verify(
            x => x.LogAudit(It.Is<string>(message => message.Contains("cancelled")), "SERVER"),
            Times.Never,
            $"build {build.Id} must not be audited as cancelled when its step update did not commit"
        );
        _logger.Verify(
            x => x.LogWarning(It.Is<string>(message => message.Contains(build.Id) && message.Contains("did not commit"))),
            Times.Once,
            $"build {build.Id} still running={running} after exhausted step updates, and cleanup did not say so"
        );
    }

    private static BuildsService Service(IBuildsContext context, IUksfLogger logger) =>
        new(
            context,
            new Mock<IBuildStepService>().Object,
            new Mock<IAccountContext>().Object,
            new Mock<IHttpContextService>().Object,
            new Mock<IBuildProcessTracker>().Object,
            logger
        );

    private static async Task<DomainModpackBuild> Seed(IBuildsContext context, bool running)
    {
        var build = new DomainModpackBuild
        {
            BuildNumber = 9,
            Running = true,
            Steps =
            [
                new ModpackBuildStep("Build UKSF")
                {
                    Index = 0,
                    Revision = 5,
                    Running = running,
                    Logs = [new ModpackBuildStepLogItem { Text = "committed" }]
                }
            ]
        };
        await context.Add(build);
        return build;
    }

    private static ModpackBuildStep Copy(ModpackBuildStep step) =>
        new(step.Name)
        {
            Index = step.Index,
            Revision = step.Revision,
            Running = step.Running,
            Finished = step.Finished,
            BuildResult = step.BuildResult,
            Logs = step.Logs.Select(item => new ModpackBuildStepLogItem { Text = item.Text, Colour = item.Colour }).ToList()
        };

    private async Task<DomainModpackBuild> StoredTyped(string id) =>
        await _database.GetCollection<DomainModpackBuild>("modpackBuilds").Find(x => x.Id == id).FirstAsync();

    private async Task<BsonDocument> StoredDocument(string id) =>
        await _database.GetCollection<BsonDocument>("modpackBuilds").Find(Builders<BsonDocument>.Filter.Eq("_id", ObjectId.Parse(id))).FirstAsync();

    private async Task<BsonDocument> StoredStep(string id)
    {
        var document = await StoredDocument(id);
        var steps = document.TryGetValue("steps", out var camelSteps) ? camelSteps : document["Steps"];
        return steps.AsBsonArray[0].AsBsonDocument;
    }

    private async Task<long> StoredRevision(string id)
    {
        var stored = await StoredStep(id);
        return stored.TryGetValue("revision", out var camel) ? camel.ToInt64() :
            stored.TryGetValue("Revision", out var pascal)   ? pascal.ToInt64() : 0;
    }

    private static bool Flag(BsonDocument document, string camel, string pascal) =>
        document.TryGetValue(camel, out var camelValue) ? camelValue.AsBoolean : document[pascal].AsBoolean;

    private static List<string> Logs(BsonDocument step)
    {
        if (!step.TryGetValue("logs", out var camelLogs) && !step.TryGetValue("Logs", out camelLogs))
        {
            return [];
        }

        return camelLogs.AsBsonArray
                        .Select(item => item.AsBsonDocument.TryGetValue("text", out var text) ? text.AsString : item.AsBsonDocument["Text"].AsString)
                        .ToList();
    }
}
