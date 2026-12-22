using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Commands;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using Xunit;

namespace UKSF.Api.Tests.Commands;

public class UnitTopologyConcurrencyTests
{
    [Fact]
    public async Task Conflicting_edits_cannot_create_a_cycle_or_missing_parent()
    {
        var root = ObjectId.GenerateNewId().ToString();
        var a = ObjectId.GenerateNewId().ToString();
        var b = ObjectId.GenerateNewId().ToString();
        var parents = new Dictionary<string, string>
        {
            [root] = ObjectId.Empty.ToString(),
            [a] = root,
            [b] = root
        };
        var sync = new object();
        var bothWriting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;

        DomainUnit Unit(string id, string parent) =>
            new()
            {
                Id = id,
                Name = id,
                Shortname = id,
                Parent = parent,
                Members = []
            };

        DomainUnit[] Snapshot()
        {
            lock (sync) return parents.Select(pair => Unit(pair.Key, pair.Value)).ToArray();
        }

        var context = new Mock<IUnitsContext>();
        context.Setup(x => x.Get()).Returns(Snapshot);
        context.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>()))
               .Returns((Func<DomainUnit, bool> predicate) => Snapshot().SingleOrDefault(predicate));
        context.Setup(x => x.GetSingle(It.IsAny<string>())).Returns((string id) => Snapshot().SingleOrDefault(unit => unit.Id == id));
        context.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainUnit>>()))
               .Returns(async (string id, UpdateDefinition<DomainUnit> _) =>
                   {
                       if (Interlocked.Increment(ref writes) == 2) bothWriting.TrySetResult();
                       await Task.WhenAny(bothWriting.Task, Task.Delay(500));
                       lock (sync) parents[id] = id == a ? b : a;
                   }
               );
        var handler = new UpdateUnitCommandHandler(context.Object, Mock.Of<IUksfLogger>(), Mock.Of<IAccountContext>(), Mock.Of<IEventBus>());

        async Task<bool> TryEdit(string id, string parent)
        {
            try
            {
                await handler.ExecuteAsync(new UpdateUnitCommand(id, Unit(id, parent)));
                return true;
            }
            catch (BadRequestException)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(TryEdit(a, b), TryEdit(b, a));

        results.Count(result => result).Should().Be(1);
        var final = Snapshot().ToDictionary(unit => unit.Id, unit => unit.Parent);
        foreach (var id in new[] { a, b })
        {
            var visited = new HashSet<string>();
            var current = id;
            while (current != root)
            {
                visited.Add(current).Should().BeTrue($"unit {id} must not have a cycle");
                final.Should().ContainKey(current, $"unit {id} must not have a missing parent");
                current = final[current];
            }
        }
    }
}
