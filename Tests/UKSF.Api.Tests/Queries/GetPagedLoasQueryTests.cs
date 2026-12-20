using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Queries;
using Xunit;

namespace UKSF.Api.Tests.Queries;

public class GetPagedLoasQueryTests
{
    private static readonly RenderArgs<DomainLoaWithAccount> LoaRenderArgs = new(
        BsonSerializer.SerializerRegistry.GetSerializer<DomainLoaWithAccount>(),
        BsonSerializer.SerializerRegistry
    );

    private readonly Mock<ILoaContext> _mockLoaContext = new();
    private readonly Mock<IAccountContext> _mockAccountContext = new();
    private readonly Mock<IUnitsContext> _mockUnitsContext = new();
    private readonly Mock<IHttpContextService> _mockHttpContextService = new();
    private readonly Mock<IUnitsService> _mockUnitsService = new();
    private readonly Mock<IClock> _mockClock = new();
    private readonly GetPagedLoasQuery _subject;

    private SortDefinition<DomainLoaWithAccount> _capturedSort;
    private FilterDefinition<DomainLoaWithAccount> _capturedFilter;

    public GetPagedLoasQueryTests()
    {
        _mockClock.Setup(x => x.Today()).Returns(new DateTime(2024, 1, 15));
        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns([new DomainAccount { Id = "507f1f77bcf86cd799439011" }]);
        _mockLoaContext.Setup(x => x.BuildPagedComplexQuery(It.IsAny<string>(), It.IsAny<Func<string, FilterDefinition<DomainLoaWithAccount>>>()))
                       .Returns(Builders<DomainLoaWithAccount>.Filter.Empty);
        _mockLoaContext.Setup(x => x.GetPaged(
                                  It.IsAny<int>(),
                                  It.IsAny<int>(),
                                  It.IsAny<Func<IMongoCollection<DomainLoa>, IAggregateFluent<DomainLoaWithAccount>>>(),
                                  It.IsAny<SortDefinition<DomainLoaWithAccount>>(),
                                  It.IsAny<FilterDefinition<DomainLoaWithAccount>>()
                              )
                       )
                       .Callback<int, int, Func<IMongoCollection<DomainLoa>, IAggregateFluent<DomainLoaWithAccount>>, SortDefinition<DomainLoaWithAccount>,
                           FilterDefinition<DomainLoaWithAccount>>((_, _, _, sort, filter) =>
                           {
                               _capturedSort = sort;
                               _capturedFilter = filter;
                           }
                       )
                       .Returns(new PagedResult<DomainLoaWithAccount>(0, []));

        _subject = new GetPagedLoasQuery(
            _mockLoaContext.Object,
            _mockAccountContext.Object,
            _mockUnitsContext.Object,
            _mockHttpContextService.Object,
            _mockUnitsService.Object,
            _mockClock.Object
        );
    }

    private BsonDocument RenderFilter() => _capturedFilter.Render(LoaRenderArgs);

    private BsonDocument RenderSort() => _capturedSort.Render(LoaRenderArgs);

    [Fact]
    public async Task ExecuteAsync_returns_result_and_passes_paging_and_query()
    {
        var expectedResult = new PagedResult<DomainLoaWithAccount>(1, [new DomainLoaWithAccount { Id = "loa1" }]);
        _mockLoaContext.Setup(x => x.GetPaged(
                                  3,
                                  25,
                                  It.IsAny<Func<IMongoCollection<DomainLoa>, IAggregateFluent<DomainLoaWithAccount>>>(),
                                  It.IsAny<SortDefinition<DomainLoaWithAccount>>(),
                                  It.IsAny<FilterDefinition<DomainLoaWithAccount>>()
                              )
                       )
                       .Returns(expectedResult);

        var result = await _subject.ExecuteAsync(
            new GetPagedLoasQueryArgs(3, 25, "search term", LoaSelectionMode.Current, LoaDateMode.All, null, LoaViewMode.All)
        );

        result.Should().BeSameAs(expectedResult);
        _mockLoaContext.Verify(x => x.BuildPagedComplexQuery("search term", It.IsAny<Func<string, FilterDefinition<DomainLoaWithAccount>>>()), Times.Once);
    }

    [Fact]
    public async Task ViewMode_Mine_filters_by_current_user_without_querying_accounts_or_units()
    {
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("507f1f77bcf86cd799439012");

        await _subject.ExecuteAsync(new GetPagedLoasQueryArgs(1, 10, "", LoaSelectionMode.Current, LoaDateMode.All, null, LoaViewMode.Mine));

        RenderFilter()
            .Should()
            .BeEquivalentTo(
                Builders<DomainLoaWithAccount>.Filter.And(
                                                  Builders<DomainLoaWithAccount>.Filter.Lte(x => x.Start, new DateTime(2024, 1, 15)),
                                                  Builders<DomainLoaWithAccount>.Filter.Gte(x => x.End, new DateTime(2024, 1, 15)),
                                                  Builders<DomainLoaWithAccount>.Filter.Eq(x => x.Recipient, "507f1f77bcf86cd799439012")
                                              )
                                              .Render(LoaRenderArgs)
            );
        _mockAccountContext.Verify(x => x.Get(It.IsAny<Func<DomainAccount, bool>>()), Times.Never);
        _mockAccountContext.Verify(x => x.GetSingle(It.IsAny<string>()), Times.Never);
        _mockUnitsService.Verify(x => x.GetAllChildren(It.IsAny<DomainUnit>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task ViewMode_All_filters_by_member_accounts_only()
    {
        var accounts = new List<DomainAccount>
        {
            new() { Id = "507f1f77bcf86cd799439013", MembershipState = MembershipState.Member },
            new() { Id = "507f1f77bcf86cd799439014", MembershipState = MembershipState.Unconfirmed },
            new() { Id = "507f1f77bcf86cd799439015", MembershipState = MembershipState.Confirmed }
        };
        _mockAccountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns<Func<DomainAccount, bool>>(pred => accounts.Where(pred).ToList());

        await _subject.ExecuteAsync(new GetPagedLoasQueryArgs(1, 10, "", LoaSelectionMode.Current, LoaDateMode.All, null, LoaViewMode.All));

        var rendered = RenderFilter().ToJson();
        rendered.Should().Contain("507f1f77bcf86cd799439013").And.NotContain("507f1f77bcf86cd799439014").And.NotContain("507f1f77bcf86cd799439015");
        _mockUnitsService.Verify(x => x.GetAllChildren(It.IsAny<DomainUnit>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task ViewMode_Coc_filters_by_unit_and_child_members()
    {
        var account = new DomainAccount { Id = "507f1f77bcf86cd799439012", UnitAssignment = "Bravo" };
        var parentUnit = new DomainUnit { Name = "Bravo", Members = ["507f1f77bcf86cd799439013"] };
        var childUnit = new DomainUnit { Name = "Bravo-1", Members = ["507f1f77bcf86cd799439016", "507f1f77bcf86cd799439017"] };
        var units = new List<DomainUnit> { new() { Name = "Alpha" }, parentUnit };

        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("507f1f77bcf86cd799439012");
        _mockAccountContext.Setup(x => x.GetSingle("507f1f77bcf86cd799439012")).Returns(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns<Func<DomainUnit, bool>>(pred => units.FirstOrDefault(pred));
        _mockUnitsService.Setup(x => x.GetAllChildren(parentUnit, true)).Returns([parentUnit, childUnit]);

        await _subject.ExecuteAsync(new GetPagedLoasQueryArgs(1, 10, "", LoaSelectionMode.Current, LoaDateMode.All, null, LoaViewMode.Coc));

        RenderFilter().ToJson().Should().Contain("507f1f77bcf86cd799439013").And.Contain("507f1f77bcf86cd799439016").And.Contain("507f1f77bcf86cd799439017");
    }

    [Theory]
    [InlineData(2024, 1, 15, 2024, 1, 20)]
    [InlineData(2024, 1, 16, 2024, 1, 20)]
    [InlineData(2024, 1, 17, 2024, 1, 20)]
    [InlineData(2024, 1, 18, 2024, 1, 20)]
    [InlineData(2024, 1, 19, 2024, 1, 20)]
    [InlineData(2024, 1, 20, 2024, 1, 20)]
    [InlineData(2024, 1, 21, 2024, 1, 27)]
    public async Task DateMode_NextOp_filters_on_next_Saturday(int year, int month, int day, int expYear, int expMonth, int expDay)
    {
        var today = new DateTime(year, month, day);
        var expected = new DateTime(expYear, expMonth, expDay, 0, 0, 0, DateTimeKind.Utc);
        _mockClock.Setup(x => x.Today()).Returns(today);

        await _subject.ExecuteAsync(new GetPagedLoasQueryArgs(1, 10, "", LoaSelectionMode.Current, LoaDateMode.NextOp, null, LoaViewMode.All));

        var clauses = RenderFilter()["$and"].AsBsonArray;
        clauses.Should().Contain(Builders<DomainLoaWithAccount>.Filter.Lte(x => x.Start, expected).Render(LoaRenderArgs));
        clauses.Should().Contain(Builders<DomainLoaWithAccount>.Filter.Gte(x => x.End, expected).Render(LoaRenderArgs));
    }

    [Theory]
    [InlineData(2024, 1, 15, 2024, 1, 17)]
    [InlineData(2024, 1, 16, 2024, 1, 17)]
    [InlineData(2024, 1, 17, 2024, 1, 17)]
    [InlineData(2024, 1, 18, 2024, 1, 24)]
    [InlineData(2024, 1, 19, 2024, 1, 24)]
    [InlineData(2024, 1, 20, 2024, 1, 24)]
    [InlineData(2024, 1, 21, 2024, 1, 24)]
    public async Task DateMode_NextTraining_filters_on_next_Wednesday(int year, int month, int day, int expYear, int expMonth, int expDay)
    {
        var today = new DateTime(year, month, day);
        var expected = new DateTime(expYear, expMonth, expDay, 0, 0, 0, DateTimeKind.Utc);
        _mockClock.Setup(x => x.Today()).Returns(today);

        await _subject.ExecuteAsync(new GetPagedLoasQueryArgs(1, 10, "", LoaSelectionMode.Current, LoaDateMode.NextTraining, null, LoaViewMode.All));

        var clauses = RenderFilter()["$and"].AsBsonArray;
        clauses.Should().Contain(Builders<DomainLoaWithAccount>.Filter.Lte(x => x.Start, expected).Render(LoaRenderArgs));
        clauses.Should().Contain(Builders<DomainLoaWithAccount>.Filter.Gte(x => x.End, expected).Render(LoaRenderArgs));
    }

    [Fact]
    public async Task DateMode_Select_filters_on_selected_date_at_utc_midnight()
    {
        var selected = new DateTime(2024, 3, 15, 14, 30, 0);
        var expected = new DateTime(2024, 3, 15, 0, 0, 0, DateTimeKind.Utc);

        await _subject.ExecuteAsync(new GetPagedLoasQueryArgs(1, 10, "", LoaSelectionMode.Current, LoaDateMode.Select, selected, LoaViewMode.All));

        var clauses = RenderFilter()["$and"].AsBsonArray;
        clauses.Should().Contain(Builders<DomainLoaWithAccount>.Filter.Lte(x => x.Start, expected).Render(LoaRenderArgs));
        clauses.Should().Contain(Builders<DomainLoaWithAccount>.Filter.Gte(x => x.End, expected).Render(LoaRenderArgs));
    }

    [Fact]
    public async Task DateMode_Select_with_null_date_throws_ArgumentNullException()
    {
        var act = () => _subject.ExecuteAsync(new GetPagedLoasQueryArgs(1, 10, "", LoaSelectionMode.Current, LoaDateMode.Select, null, LoaViewMode.All));

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("selectedDate");
    }

    [Theory]
    [InlineData(LoaSelectionMode.Current)]
    [InlineData(LoaSelectionMode.Future)]
    [InlineData(LoaSelectionMode.Past)]
    public async Task SelectionMode_applies_expected_filter_and_sort(LoaSelectionMode mode)
    {
        var today = new DateTime(2024, 1, 15);
        _mockClock.Setup(x => x.Today()).Returns(today);

        await _subject.ExecuteAsync(new GetPagedLoasQueryArgs(1, 10, "", mode, LoaDateMode.All, null, LoaViewMode.All));

        var expectedFilter = mode switch
        {
            LoaSelectionMode.Current => Builders<DomainLoaWithAccount>.Filter.And(
                Builders<DomainLoaWithAccount>.Filter.Lte(x => x.Start, today),
                Builders<DomainLoaWithAccount>.Filter.Gte(x => x.End, today)
            ),
            LoaSelectionMode.Future => Builders<DomainLoaWithAccount>.Filter.Gt(x => x.Start, today),
            LoaSelectionMode.Past   => Builders<DomainLoaWithAccount>.Filter.Lt(x => x.End, today),
            _                       => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        var renderedExpected = Builders<DomainLoaWithAccount>.Filter.And(
                                                                 expectedFilter,
                                                                 Builders<DomainLoaWithAccount>.Filter.Empty,
                                                                 Builders<DomainLoaWithAccount>.Filter.In(
                                                                     x => x.Recipient,
                                                                     new[] { "507f1f77bcf86cd799439011" }
                                                                 ),
                                                                 Builders<DomainLoaWithAccount>.Filter.Empty
                                                             )
                                                             .Render(LoaRenderArgs);
        RenderFilter().Should().BeEquivalentTo(renderedExpected);

        var expectedSort = mode switch
        {
            LoaSelectionMode.Current => Builders<DomainLoaWithAccount>.Sort.Combine(
                Builders<DomainLoaWithAccount>.Sort.Ascending(x => x.End),
                Builders<DomainLoaWithAccount>.Sort.Ascending(x => x.Start),
                Builders<DomainLoaWithAccount>.Sort.Ascending(x => x.Submitted)
            ),
            LoaSelectionMode.Future => Builders<DomainLoaWithAccount>.Sort.Combine(
                Builders<DomainLoaWithAccount>.Sort.Ascending(x => x.Start),
                Builders<DomainLoaWithAccount>.Sort.Ascending(x => x.End),
                Builders<DomainLoaWithAccount>.Sort.Ascending(x => x.Submitted)
            ),
            LoaSelectionMode.Past => Builders<DomainLoaWithAccount>.Sort.Combine(
                Builders<DomainLoaWithAccount>.Sort.Descending(x => x.End),
                Builders<DomainLoaWithAccount>.Sort.Descending(x => x.Start),
                Builders<DomainLoaWithAccount>.Sort.Ascending(x => x.Submitted)
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        RenderSort().Should().BeEquivalentTo(expectedSort.Render(LoaRenderArgs));
    }

    [Fact]
    public async Task BuildPagedComplexQuery_callback_escapes_regex_special_characters()
    {
        Func<string, FilterDefinition<DomainLoaWithAccount>> capturedBuilder = null;
        _mockLoaContext.Setup(x => x.BuildPagedComplexQuery(It.IsAny<string>(), It.IsAny<Func<string, FilterDefinition<DomainLoaWithAccount>>>()))
                       .Callback<string, Func<string, FilterDefinition<DomainLoaWithAccount>>>((_, builder) => capturedBuilder = builder)
                       .Returns(Builders<DomainLoaWithAccount>.Filter.Empty);

        await _subject.ExecuteAsync(new GetPagedLoasQueryArgs(1, 10, "test(special)", LoaSelectionMode.Current, LoaDateMode.All, null, LoaViewMode.All));

        var rendered = capturedBuilder("test(special)").Render(LoaRenderArgs).ToJson();
        rendered.Should().Contain(@"test\\(special\\)");
    }
}
