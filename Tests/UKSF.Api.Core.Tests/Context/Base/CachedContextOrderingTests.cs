using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Core.Tests.Context.Base;

public class CachedContextOrderingTests
{
    private readonly Mock<Core.Context.Base.IMongoCollection<DomainTestModel>> _mockDataCollection;
    private readonly TestOrderedCachedContext _testOrderedContext;

    public CachedContextOrderingTests()
    {
        Mock<IMongoCollectionFactory> mockDataCollectionFactory = new();
        Mock<IEventBus> mockEventBus = new();
        Mock<IVariablesService> mockVariablesService = new();
        _mockDataCollection = new Mock<Core.Context.Base.IMongoCollection<DomainTestModel>>();

        mockDataCollectionFactory.Setup(x => x.CreateMongoCollection<DomainTestModel>(It.IsAny<string>())).Returns(_mockDataCollection.Object);
        _mockDataCollection.Setup(x => x.Get()).Returns(() => new List<DomainTestModel>());
        mockVariablesService.Setup(x => x.GetFeatureState("USE_MEMORY_DATA_CACHE")).Returns(true);

        _testOrderedContext = new TestOrderedCachedContext(mockDataCollectionFactory.Object, mockEventBus.Object, mockVariablesService.Object, "test");
    }

    [Fact]
    public async Task Update_ById_ShouldReorderCache_WhenOrderingFieldChanges()
    {
        var itemA = new DomainTestModel { Name = "A" };
        var itemB = new DomainTestModel { Name = "B" };
        var itemC = new DomainTestModel { Name = "C" };

        _mockDataCollection.Setup(x => x.Get())
        .Returns(() => new List<DomainTestModel>
            {
                itemA,
                itemB,
                itemC
            }
        );
        _mockDataCollection.Setup(x => x.UpdateAsync(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainTestModel>>())).Returns(Task.CompletedTask);

        _testOrderedContext.Get().Select(x => x.Name).Should().ContainInOrder("A", "B", "C");

        var updatedItem = new DomainTestModel { Id = itemA.Id, Name = "Z" };
        _mockDataCollection.Setup(x => x.GetSingle(itemA.Id)).Returns(updatedItem);

        await _testOrderedContext.Update(itemA.Id, x => x.Name, "Z");

        _testOrderedContext.Get().Select(x => x.Name).Should().ContainInOrder("B", "C", "Z");
    }

    [Fact]
    public async Task Update_ById_UpdateDefinition_ShouldReorderCache_WhenOrderingFieldChanges()
    {
        var itemA = new DomainTestModel { Name = "A" };
        var itemB = new DomainTestModel { Name = "B" };
        var itemC = new DomainTestModel { Name = "C" };

        _mockDataCollection.Setup(x => x.Get())
        .Returns(() => new List<DomainTestModel>
            {
                itemA,
                itemB,
                itemC
            }
        );
        _mockDataCollection.Setup(x => x.UpdateAsync(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainTestModel>>())).Returns(Task.CompletedTask);

        _testOrderedContext.Get().Select(x => x.Name).Should().ContainInOrder("A", "B", "C");

        var updatedItem = new DomainTestModel { Id = itemA.Id, Name = "Z" };
        _mockDataCollection.Setup(x => x.GetSingle(itemA.Id)).Returns(updatedItem);

        await _testOrderedContext.Update(itemA.Id, Builders<DomainTestModel>.Update.Set(x => x.Name, "Z"));

        _testOrderedContext.Get().Select(x => x.Name).Should().ContainInOrder("B", "C", "Z");
    }

    [Fact]
    public async Task Replace_ShouldReorderCache_WhenOrderingFieldChanges()
    {
        var itemA = new DomainTestModel { Name = "A" };
        var itemB = new DomainTestModel { Name = "B" };
        var itemC = new DomainTestModel { Name = "C" };

        _mockDataCollection.Setup(x => x.Get())
        .Returns(() => new List<DomainTestModel>
            {
                itemA,
                itemB,
                itemC
            }
        );
        _mockDataCollection.Setup(x => x.ReplaceAsync(It.IsAny<string>(), It.IsAny<DomainTestModel>())).Returns(Task.CompletedTask);

        _testOrderedContext.Get().Select(x => x.Name).Should().ContainInOrder("A", "B", "C");

        var replacedItem = new DomainTestModel { Id = itemA.Id, Name = "Z" };
        _mockDataCollection.Setup(x => x.GetSingle(itemA.Id)).Returns(replacedItem);
        await _testOrderedContext.Replace(replacedItem);

        _testOrderedContext.Get().Select(x => x.Name).Should().ContainInOrder("B", "C", "Z");
    }
}
