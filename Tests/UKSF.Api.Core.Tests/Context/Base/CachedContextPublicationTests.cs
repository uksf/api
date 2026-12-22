using System.Linq;
using System.Threading;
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

public class CachedContextPublicationTests
{
    private readonly Mock<Core.Context.Base.IMongoCollection<DomainTestModel>> _collection = new();
    private readonly TestCachedContext _context;

    public CachedContextPublicationTests()
    {
        var factory = new Mock<IMongoCollectionFactory>();
        factory.Setup(x => x.CreateMongoCollection<DomainTestModel>(It.IsAny<string>())).Returns(_collection.Object);
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState("USE_MEMORY_DATA_CACHE")).Returns(true);
        _collection.Setup(x => x.Get()).Returns(() => []);
        _collection.Setup(x => x.UpdateAsync(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainTestModel>>())).Returns(Task.CompletedTask);
        _collection.Setup(x => x.ReplaceAsync(It.IsAny<string>(), It.IsAny<DomainTestModel>())).Returns(Task.CompletedTask);
        _context = new TestCachedContext(factory.Object, Mock.Of<IEventBus>(), variables.Object, "test");
    }

    [Fact]
    public async Task An_older_refresh_cannot_overwrite_a_newer_one()
    {
        var firstReadEntered = new ManualResetEventSlim(false);
        var releaseFirstRead = new ManualResetEventSlim(false);
        var secondReadStarted = new ManualResetEventSlim(false);
        var reads = 0;
        _collection.Setup(x => x.GetSingle("a"))
                   .Returns(() =>
                       {
                           var call = Interlocked.Increment(ref reads);
                           if (call == 1)
                           {
                               firstReadEntered.Set();
                               releaseFirstRead.Wait();
                               return new DomainTestModel { Id = "a", Name = "v1" };
                           }

                           secondReadStarted.Set();
                           return new DomainTestModel { Id = "a", Name = "v2" };
                       }
                   );
        _context.Get().Should().BeEmpty();
        var update = Builders<DomainTestModel>.Update.Set(x => x.Name, "written");
        var older = Task.Run(() => _context.Update("a", update));
        firstReadEntered.Wait();
        var newer = Task.Run(() => _context.Update("a", update));

        try
        {
            var readWhileOlderWasOpen = secondReadStarted.Wait(500);
            readWhileOlderWasOpen.Should().BeFalse("a later refresh read while an older refresh had not published");
        }
        finally
        {
            releaseFirstRead.Set();
        }

        await Task.WhenAll(older, newer);
        _context.GetSingle("a").Name.Should().Be("v2");
    }

    [Fact]
    public async Task Replace_of_a_deleted_document_does_not_restore_the_cache()
    {
        var stored = new DomainTestModel { Id = "a", Name = "live" };
        _collection.Setup(x => x.Get()).Returns(() => [stored]);
        _context.Get().Should().ContainSingle();
        _collection.Setup(x => x.GetSingle("a")).Returns((DomainTestModel)null);

        await _context.Replace(new DomainTestModel { Id = "a", Name = "deleted copy" });

        _context.Get().Should().BeEmpty();
    }
}
