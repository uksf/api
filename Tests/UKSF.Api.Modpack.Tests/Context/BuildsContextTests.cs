using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
using Xunit;

namespace UKSF.Api.Modpack.Tests.Context;

public class BuildsContextTests
{
    private readonly BuildsContext _buildsContext;
    private readonly Mock<Core.Context.Base.IMongoCollection<DomainModpackBuild>> _mockDataCollection;
    private readonly Mock<IEventBus> _mockEventBus;

    public BuildsContextTests()
    {
        Mock<IMongoCollectionFactory> mockDataCollectionFactory = new();
        Mock<IVariablesService> mockVariablesService = new();
        _mockEventBus = new Mock<IEventBus>();
        _mockDataCollection = new Mock<Core.Context.Base.IMongoCollection<DomainModpackBuild>>();

        mockDataCollectionFactory.Setup(x => x.CreateMongoCollection<DomainModpackBuild>(It.IsAny<string>())).Returns(_mockDataCollection.Object);
        mockVariablesService.Setup(x => x.GetFeatureState("USE_MEMORY_DATA_CACHE")).Returns(true);

        _buildsContext = new BuildsContext(mockDataCollectionFactory.Object, _mockEventBus.Object, mockVariablesService.Object);
    }

    [Fact]
    public void Should_get_collection_in_order()
    {
        DomainModpackBuild item1 = new() { BuildNumber = 4 };
        DomainModpackBuild item2 = new() { BuildNumber = 10 };
        DomainModpackBuild item3 = new() { BuildNumber = 9 };

        _mockDataCollection.Setup(x => x.Get())
        .Returns(
            new List<DomainModpackBuild>
            {
                item1,
                item2,
                item3
            }
        );

        var subject = _buildsContext.Get();

        subject.Should().ContainInOrder(item2, item3, item1);
    }

    [Fact]
    public async Task Should_update_build_step_with_event()
    {
        var id = ObjectId.GenerateNewId().ToString();
        ModpackBuildStep modpackBuildStep = new("step") { Index = 0, Running = false };
        DomainModpackBuild modpackBuild = new()
        {
            Id = id,
            BuildNumber = 1,
            Steps = [modpackBuildStep]
        };
        EventModel subject = null;

        _mockDataCollection.Setup(x => x.Get()).Returns(new List<DomainModpackBuild>());
        _mockDataCollection.Setup(x => x.FindAndUpdateAsync(It.IsAny<FilterDefinition<DomainModpackBuild>>(), It.IsAny<UpdateDefinition<DomainModpackBuild>>()))
                           .ReturnsAsync(modpackBuild);
        _mockEventBus.Setup(x => x.Send(It.IsAny<EventModel>())).Callback<EventModel>(x => subject = x);

        await _buildsContext.Update(modpackBuild, modpackBuildStep);

        modpackBuildStep.Revision.Should().Be(1);
        subject.Data.Should().BeOfType<ModpackBuildStepEventData>();
        ((ModpackBuildStepEventData)subject.Data).BuildStep.Should().NotBeSameAs(modpackBuildStep);
        ((ModpackBuildStepEventData)subject.Data).BuildStep.Revision.Should().Be(1);
    }

    [Fact]
    public async Task Should_update_build_with_event_data()
    {
        var id = ObjectId.GenerateNewId().ToString();
        EventModel subject = null;
        var stored = new DomainModpackBuild
        {
            Id = id,
            BuildNumber = 1,
            Running = true,
            Version = "stored"
        };
        var caller = new DomainModpackBuild
        {
            Id = id,
            BuildNumber = 1,
            Version = "caller"
        };

        _mockDataCollection.Setup(x => x.FindAndUpdateAsync(It.IsAny<FilterDefinition<DomainModpackBuild>>(), It.IsAny<UpdateDefinition<DomainModpackBuild>>()))
                           .ReturnsAsync(stored);
        _mockDataCollection.Setup(x => x.Get()).Returns(new List<DomainModpackBuild> { stored });
        _mockDataCollection.Setup(x => x.GetSingle(id)).Returns(stored);
        _mockEventBus.Setup(x => x.Send(It.IsAny<EventModel>())).Callback<EventModel>(x => subject = x);

        await _buildsContext.Update(caller, Builders<DomainModpackBuild>.Update.Set(x => x.Running, true));

        var published = subject.Data.Should().BeOfType<ModpackBuildEventData>().Subject.Build;
        published.Should().NotBeSameAs(caller);
        published.Version.Should().Be("stored");
        published.Running.Should().BeTrue();
    }
}
