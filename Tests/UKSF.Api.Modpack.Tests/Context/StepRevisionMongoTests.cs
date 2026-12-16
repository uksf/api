using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Modpack.Tests.Context;

public sealed class StepRevisionMongoTests : IDisposable
{
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly IMongoDatabase _database;
    private readonly List<EventModel> _events = [];
    private readonly BuildsContext _context;

    public StepRevisionMongoTests()
    {
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"builds-{ObjectId.GenerateNewId()}");
        var bus = new Mock<IEventBus>();
        bus.Setup(x => x.Send(It.IsAny<EventModel>())).Callback<EventModel>(_events.Add);
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState(It.IsAny<string>())).Returns(false);
        _context = new BuildsContext(new MongoCollectionFactory(_database), bus.Object, variables.Object);
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task Each_published_step_stores_and_broadcasts_a_higher_revision()
    {
        var step = new ModpackBuildStep("Build UKSF") { Index = 0, Logs = [new ModpackBuildStepLogItem { Text = "inline 2/10" }] };
        var build = new DomainModpackBuild
        {
            Id = ObjectId.GenerateNewId().ToString(),
            BuildNumber = 9,
            Steps = [step]
        };
        await _context.Add(build);

        step.Logs = [new ModpackBuildStepLogItem { Text = "inline 2/10" }];
        await _context.Update(build, step);
        var first = await StoredRevision(build.Id);
        PublishedRevision().Should().Be(first);

        step.Logs = [new ModpackBuildStepLogItem { Text = "inline 1/10" }, new ModpackBuildStepLogItem { Text = "appended after inline" }];
        await _context.Update(build, step);
        var second = await StoredRevision(build.Id);
        second.Should().BeGreaterThan(first);
        PublishedRevision().Should().Be(second);
    }

    private async Task<long> StoredRevision(string id)
    {
        var document = await _database.GetCollection<BsonDocument>("modpackBuilds")
                                      .Find(Builders<BsonDocument>.Filter.Eq("_id", ObjectId.Parse(id)))
                                      .FirstAsync();
        var steps = document.TryGetValue("steps", out var camelSteps) ? camelSteps : document["Steps"];
        var stored = steps.AsBsonArray[0].AsBsonDocument;
        return stored.TryGetValue("revision", out var camel) ? camel.ToInt64() :
            stored.TryGetValue("Revision", out var pascal)   ? pascal.ToInt64() : 0;
    }

    private long PublishedRevision()
    {
        var data = _events.FindLast(item => item.Data is ModpackBuildStepEventData)?.Data as ModpackBuildStepEventData;
        data.Should().NotBeNull();
        var json = JsonSerializer.Serialize(data.BuildStep, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        using var document = JsonDocument.Parse(json);
        document.RootElement.TryGetProperty("revision", out var revision).Should().BeTrue("the published step must carry its revision");
        return revision.GetInt64();
    }
}
