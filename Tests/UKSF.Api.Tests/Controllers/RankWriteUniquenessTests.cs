using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public class RankWriteUniquenessTests
{
    [Theory]
    [InlineData("add-edit", "name")]
    [InlineData("add-edit", "teamspeak")]
    [InlineData("edit-edit", "name")]
    [InlineData("edit-edit", "teamspeak")]
    public async Task Overlapping_writes_cannot_store_the_same_rank_name_or_teamspeak_group(string pair, string field)
    {
        var store = new RacingRanks();
        store.Seed(Rank("a", "Private", "1", 0));
        store.Seed(Rank("b", "Corporal", "2", 1));
        if (pair == "edit-edit")
        {
            store.Seed(Rank("c", "Lance Corporal", "3", 2));
        }

        var controller = new RanksController(
            Mock.Of<IAccountContext>(),
            store.Context,
            Mock.Of<IAssignmentService>(),
            Mock.Of<INotificationsService>(),
            Mock.Of<IUksfLogger>()
        );
        var left = Left(field, pair);
        var right = Right(field, pair);
        store.Track(left);
        store.Track(right);

        var results = await Task.WhenAll(Run(() => Write(controller, pair, left, adding: true)), Run(() => Write(controller, pair, right, adding: false)));
        var stored = store.Snapshot();
        var detail =
            $"stored [{string.Join("; ", stored.Select(x => $"{x.Id}:{x.Name}/{x.TeamspeakGroup}"))}] errors [{string.Join("; ", results.Where(x => x is not null).Select(x => $"{x.GetType().Name}: {x.Message}"))}]";
        if (field == "name")
        {
            stored.Count(x => string.Equals(x.Name?.Trim(), "Sergeant", StringComparison.OrdinalIgnoreCase)).Should().Be(1, detail);
        }
        else
        {
            stored.Count(x => x.TeamspeakGroup == "9").Should().Be(1, detail);
        }

        results.Count(x => x is null).Should().Be(1, detail);
        results.Should().ContainSingle(x => x is BadRequestException, detail).Which.Message.Should().Be("That rank name or TeamSpeak group is already in use");
    }

    [Fact]
    public async Task A_rank_can_keep_its_own_name_in_another_case_and_its_own_teamspeak_group()
    {
        var store = new RacingRanks();
        store.Seed(Rank("a", "Private", "1", 0));
        store.Seed(Rank("b", "Corporal", "2", 1));
        var controller = new RanksController(
            Mock.Of<IAccountContext>(),
            store.Context,
            Mock.Of<IAssignmentService>(),
            Mock.Of<INotificationsService>(),
            Mock.Of<IUksfLogger>()
        );
        var edit = new DomainRank
        {
            Id = "a",
            Name = " private ",
            Abbreviation = "Pte",
            TeamspeakGroup = "1"
        };
        store.Track(edit);

        await controller.EditRank(edit);

        var stored = store.Snapshot().Single(x => x.Id == "a");
        stored.Name.Should().Be("private");
        stored.TeamspeakGroup.Should().Be("1");
        store.Snapshot().Should().ContainSingle(x => x.TeamspeakGroup == "1");
    }

    private static DomainRank Left(string field, string pair)
    {
        if (pair == "add-edit")
        {
            return field == "name"
                ? new DomainRank
                {
                    Name = " Sergeant ",
                    Abbreviation = "Sgt",
                    TeamspeakGroup = "8"
                }
                : new DomainRank
                {
                    Name = "Recruit",
                    Abbreviation = "Rct",
                    TeamspeakGroup = "9"
                };
        }

        return field == "name"
            ? new DomainRank
            {
                Id = "b",
                Name = "Sergeant",
                Abbreviation = "Sgt",
                TeamspeakGroup = "2"
            }
            : new DomainRank
            {
                Id = "b",
                Name = "Corporal",
                Abbreviation = "Cpl",
                TeamspeakGroup = "9"
            };
    }

    private static DomainRank Right(string field, string pair)
    {
        if (pair == "add-edit")
        {
            return field == "name"
                ? new DomainRank
                {
                    Id = "a",
                    Name = "sergeant",
                    Abbreviation = "Sgt",
                    TeamspeakGroup = "1"
                }
                : new DomainRank
                {
                    Id = "a",
                    Name = "Private",
                    Abbreviation = "Pte",
                    TeamspeakGroup = "9"
                };
        }

        return field == "name"
            ? new DomainRank
            {
                Id = "c",
                Name = " sergeant ",
                Abbreviation = "Sgt",
                TeamspeakGroup = "3"
            }
            : new DomainRank
            {
                Id = "c",
                Name = "Lance Corporal",
                Abbreviation = "LCpl",
                TeamspeakGroup = "9"
            };
    }

    private static Task Write(RanksController controller, string pair, DomainRank rank, bool adding)
    {
        if (adding && pair == "add-edit")
        {
            return controller.AddRank(rank);
        }

        return controller.EditRank(rank);
    }

    private static DomainRank Rank(string id, string name, string group, int order) =>
        new()
        {
            Id = id,
            Name = name,
            Abbreviation = name[..1],
            TeamspeakGroup = group,
            Order = order
        };

    private static async Task<Exception> Run(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private sealed class RacingRanks
    {
        private readonly Dictionary<string, DomainRank> _tracked = [];
        private readonly List<DomainRank> _ranks = [];
        private readonly object _sync = new();
        private readonly TaskCompletionSource _bothWriting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _writes;

        public RacingRanks()
        {
            var context = new Mock<IRanksContext>();
            context.Setup(x => x.Get()).Returns(Snapshot);
            context.Setup(x => x.GetSingle(It.IsAny<Func<DomainRank, bool>>()))
                   .Returns((Func<DomainRank, bool> predicate) => Snapshot().FirstOrDefault(predicate));
            context.Setup(x => x.Add(It.IsAny<DomainRank>())).Returns((DomainRank rank) => Write(() => _ranks.Add(Copy(rank))));
            context.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainRank>>()))
                   .Returns((string id, UpdateDefinition<DomainRank> _) => Write(() => CopyOnto(_ranks.Single(x => x.Id == id), _tracked[id])));
            Context = context.Object;
        }

        public IRanksContext Context { get; }

        public void Seed(DomainRank rank) => _ranks.Add(Copy(rank));

        public void Track(DomainRank rank)
        {
            if (!string.IsNullOrEmpty(rank.Id))
            {
                _tracked[rank.Id] = rank;
            }
        }

        public DomainRank[] Snapshot()
        {
            lock (_sync)
            {
                return _ranks.Select(Copy).ToArray();
            }
        }

        private async Task Write(Action change)
        {
            if (Interlocked.Increment(ref _writes) == 2)
            {
                _bothWriting.TrySetResult();
            }

            await Task.WhenAny(_bothWriting.Task, Task.Delay(500));
            lock (_sync)
            {
                change();
            }
        }

        private static void CopyOnto(DomainRank target, DomainRank source)
        {
            target.Name = source.Name;
            target.Abbreviation = source.Abbreviation;
            target.TeamspeakGroup = source.TeamspeakGroup;
            target.DiscordRoleId = source.DiscordRoleId;
        }

        private static DomainRank Copy(DomainRank rank) =>
            new()
            {
                Id = rank.Id,
                Name = rank.Name,
                Abbreviation = rank.Abbreviation,
                TeamspeakGroup = rank.TeamspeakGroup,
                DiscordRoleId = rank.DiscordRoleId,
                Order = rank.Order
            };
    }
}
