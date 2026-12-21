using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Models;
using Xunit;

namespace UKSF.Api.Core.Tests.Context;

public class ContextCacheConcurrencyTests
{
    private class TestItem : MongoObject
    {
        public int Value { get; set; }
    }

    [Fact]
    public void Concurrent_UpdateItem_calls_do_not_lose_updates()
    {
        var cache = new ContextCache<TestItem>();
        cache.SetData([]);

        Parallel.For(0, 200, i => cache.UpdateItem(new TestItem { Id = $"id-{i}", Value = i }));

        cache.Data.Should().HaveCount(200);
        cache.Data.Select(x => x.Id).Should().BeEquivalentTo(Enumerable.Range(0, 200).Select(i => $"id-{i}"));
    }

    [Fact]
    public void UpdateItem_with_reorder_applies_update_and_sort_atomically()
    {
        var cache = new ContextCache<TestItem>();
        cache.SetData([new TestItem { Id = "b", Value = 2 }, new TestItem { Id = "a", Value = 1 }]);

        cache.UpdateItem(new TestItem { Id = "c", Value = 0 }, items => items.OrderBy(x => x.Value));

        cache.Data.Select(x => x.Id).Should().Equal("c", "a", "b");
    }
}
