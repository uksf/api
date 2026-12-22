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
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.EventHandlers;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Signalr.Clients;
using UKSF.Api.Modpack.Signalr.Hubs;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Modpack.Tests.Context;

public sealed class BuildPublicationTests : IDisposable
{
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly IMongoDatabase _database;

    public BuildPublicationTests()
    {
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"builds-{ObjectId.GenerateNewId()}");
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task Releasing_an_older_step_after_a_newer_one_and_finish_does_not_regress()
    {
        var bus = new HoldingBus();
        var context = Context(new MongoCollectionFactory(_database), bus);
        var build = await Seed(context, 5);
        var first = build.Steps[0].Copy();
        first.Logs = [new ModpackBuildStepLogItem { Text = "revision-n" }];
        await context.Update(build, first);
        var second = first.Copy();
        second.Running = false;
        second.Finished = true;
        second.Logs = [new ModpackBuildStepLogItem { Text = "revision-n-plus" }];
        await context.Update(build, second);
        await context.TryFinish(build.Id, ModpackBuildResult.Cancelled, DateTime.UtcNow);
        var sentinel = await Seed(context, 1);
        await context.Update(sentinel, sentinel.Steps[0].Copy());

        var revisions = new List<long>();
        var phases = new List<int>();
        var client = new Mock<IModpackClient>();
        var sentinelClient = new Mock<IModpackClient>();
        var all = new Mock<IModpackClient>();
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Setup(x => x.ReceiveBuildStep(It.IsAny<ModpackBuildStep>()))
              .Callback<ModpackBuildStep>(step => revisions.Add(step.Revision))
              .Returns(Task.CompletedTask);
        all.Setup(x => x.ReceiveBuild(It.IsAny<ModpackBuildSummary>()))
           .Callback<ModpackBuildSummary>(summary => phases.Add(
                                              summary.Finished ? 2 :
                                              summary.Running  ? 1 : 0
                                          )
           )
           .Returns(Task.CompletedTask);
        all.Setup(x => x.ReceiveReleaseCandidateBuild(It.IsAny<ModpackBuildSummary>())).Returns(Task.CompletedTask);
        sentinelClient.Setup(x => x.ReceiveBuildStep(It.IsAny<ModpackBuildStep>())).Callback(() => seen.TrySetResult()).Returns(Task.CompletedTask);
        var clients = new Mock<IHubClients<IModpackClient>>();
        var hub = new Mock<IHubContext<ModpackHub, IModpackClient>>();
        hub.Setup(x => x.Clients).Returns(clients.Object);
        clients.Setup(x => x.All).Returns(all.Object);
        clients.Setup(x => x.Group(build.Id)).Returns(client.Object);
        clients.Setup(x => x.Group(sentinel.Id)).Returns(sentinelClient.Object);
        new BuildsEventHandler(bus, hub.Object, new Mock<IUksfLogger>().Object).Init();

        bus.Release(Step(bus, build.Id, 7));
        bus.Release(bus.Held.Single(item => item.Data is ModpackBuildEventData data && data.Build.Id == build.Id));
        bus.Release(Step(bus, build.Id, 6));
        bus.Release(Step(bus, sentinel.Id, 2));
        await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));

        string.Join(",", revisions).Should().Be("7", $"observed step revisions regressed after finish: {string.Join(",", revisions)}");
        phases.Should().NotBeEmpty("finish was not observed");
        phases.Should().OnlyContain(phase => phase == 2, $"build phase regressed: {string.Join(",", phases)}");
    }

    [Fact]
    public async Task A_write_to_a_removed_build_does_not_emit_the_caller()
    {
        var bus = new HoldingBus();
        var context = Context(new MongoCollectionFactory(_database), bus);
        var build = await Seed(context, 1);
        await _database.GetCollection<DomainModpackBuild>("modpackBuilds").DeleteOneAsync(x => x.Id == build.Id);
        build.Version = "caller-preimage";

        await context.Update(build, Builders<DomainModpackBuild>.Update.Set(x => x.Version, build.Version));

        var emitted = bus.Held.Select(item => item.Data).OfType<ModpackBuildEventData>().Select(item => item.Build.Version).ToList();
        emitted.Should().BeEmpty($"{build.Id} was removed and the write still emitted [{string.Join(",", emitted)}]");
    }

    [Fact]
    public async Task A_finish_whose_follow_up_read_misses_does_not_emit_the_preimage()
    {
        var gate = new BuildWriteGate(_database) { DeleteAfterMatch = true };
        var bus = new HoldingBus();
        var context = Context(new SingleCollectionFactory(gate), bus);
        var build = await Seed(context, 1);
        await _database.GetCollection<DomainModpackBuild>("modpackBuilds")
                       .UpdateOneAsync(x => x.Id == build.Id, Builders<DomainModpackBuild>.Update.Set(x => x.Steps[0].Running, false));

        await context.TryFinish(build.Id, ModpackBuildResult.Cancelled, DateTime.UtcNow);

        var emitted = bus.Held.Select(item => item.Data)
                         .OfType<ModpackBuildEventData>()
                         .Select(item => $"{item.Build.Id} finished={item.Build.Finished} result={item.Build.BuildResult}")
                         .ToList();
        emitted.Should().BeEmpty($"finish read missed and emitted the pre-update build: {string.Join(" | ", emitted)}");
    }

    private BuildsContext Context(IMongoCollectionFactory factory, IEventBus bus)
    {
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState(It.IsAny<string>())).Returns(false);
        return new BuildsContext(factory, bus, variables.Object);
    }

    private static async Task<DomainModpackBuild> Seed(IBuildsContext context, long revision)
    {
        var build = new DomainModpackBuild
        {
            BuildNumber = 4,
            Environment = GameEnvironment.Development,
            Steps =
            [
                new ModpackBuildStep("Build UKSF")
                {
                    Index = 0,
                    Revision = revision,
                    Running = true
                }
            ]
        };
        await context.Add(build);
        return build;
    }

    private static EventModel Step(HoldingBus bus, string id, long revision) =>
        bus.Held.Single(item => item.Data is ModpackBuildStepEventData data && data.BuildId == id && data.BuildStep.Revision == revision);

    private sealed class HoldingBus : IEventBus
    {
        private readonly System.Reactive.Subjects.Subject<EventModel> _live = new();
        public List<EventModel> Held { get; } = [];
        public void Send(EventModel eventModel) => Held.Add(eventModel);
        public void Send(EventData data, string eventSource) => Send(new EventModel(EventType.None, data, eventSource));
        public IObservable<EventModel> AsObservable() => _live;
        public void Release(EventModel model) => _live.OnNext(model);
    }
}
