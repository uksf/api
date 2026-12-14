using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public class CommandRequestsHistoryControllerTests
{
    private readonly Mock<ICommandRequestArchiveContext> _mockArchiveContext = new();
    private readonly Mock<IDisplayNameService> _mockDisplayNameService = new();
    private readonly CommandRequestsHistoryController _subject;
    private readonly string _reviewerId = ObjectId.GenerateNewId().ToString();
    private readonly string _overriderId = ObjectId.GenerateNewId().ToString();

    public CommandRequestsHistoryControllerTests()
    {
        var commandRequestService = new CommandRequestService(null, null, null, null, null, null, null, null, null, null);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(_reviewerId)).Returns("Maj.Ashworth.R");
        _mockDisplayNameService.Setup(x => x.GetDisplayName(_overriderId)).Returns("WO2.Kendrick.D");
        _subject = new CommandRequestsHistoryController(_mockArchiveContext.Object, commandRequestService, _mockDisplayNameService.Object);
    }

    private void GivenArchive(params DomainCommandRequest[] requests)
    {
        _mockArchiveContext.Setup(x => x.GetPaged(
                                      It.IsAny<int>(),
                                      It.IsAny<int>(),
                                      It.IsAny<SortDirection>(),
                                      It.IsAny<string>(),
                                      It.IsAny<IEnumerable<Expression<Func<DomainCommandRequest, object>>>>(),
                                      It.IsAny<string>()
                                  )
                           )
                           .Returns(new PagedResult<DomainCommandRequest>(42, requests));
    }

    [Fact]
    public void Get_PagesArchiveNewestFirstWithQuery()
    {
        GivenArchive();

        var result = _subject.Get(2, 25, "Fenwick");

        result.TotalCount.Should().Be(42);
        _mockArchiveContext.Verify(
            x => x.GetPaged(2, 25, SortDirection.Descending, "dateCreated", It.IsAny<IEnumerable<Expression<Func<DomainCommandRequest, object>>>>(), "Fenwick"),
            Times.Once
        );
    }

    [Fact]
    public void Get_ClampsPageAndPageSize()
    {
        GivenArchive();

        _subject.Get(0, 5000, null);

        _mockArchiveContext.Verify(
            x => x.GetPaged(1, 100, SortDirection.Descending, "dateCreated", It.IsAny<IEnumerable<Expression<Func<DomainCommandRequest, object>>>>(), null),
            Times.Once
        );
    }

    [Fact]
    public void Get_ApprovedRequest_ReportsApprovedWithReviewerNames()
    {
        GivenArchive(
            new DomainCommandRequest
            {
                Type = CommandRequestType.Promotion,
                Reason = "",
                Reviews = new Dictionary<string, ReviewState> { [_reviewerId] = ReviewState.Approved }
            }
        );

        var item = _subject.Get(1, 50, null).Data.Single();

        item.State.Should().Be(ReviewState.Approved);
        item.Overridden.Should().BeFalse();
        item.OverriddenBy.Should().BeNull();
        item.DisplayReason.Should().Be("None given");
        item.DisplayType.Should().Be("Promotion");
        item.ColorKey.Should().Be("promotion");
        item.Reviews.Single().Name.Should().Be("Maj.Ashworth.R");
    }

    [Fact]
    public void Get_RejectedRequest_ReportsRejected()
    {
        GivenArchive(
            new DomainCommandRequest
            {
                Type = CommandRequestType.Transfer,
                Reason = "Moving",
                Reviews = new Dictionary<string, ReviewState> { [_reviewerId] = ReviewState.Rejected, [_overriderId] = ReviewState.Pending }
            }
        );

        var item = _subject.Get(1, 50, null).Data.Single();

        item.State.Should().Be(ReviewState.Rejected);
        item.DisplayReason.Should().Be("Moving");
        item.ColorKey.Should().Be("transfer");
    }

    [Fact]
    public void Get_OverriddenRequest_ReportsOverrideStateAndActor()
    {
        GivenArchive(
            new DomainCommandRequest
            {
                Type = CommandRequestType.ChainOfCommandPosition,
                Reviews = new Dictionary<string, ReviewState> { [_reviewerId] = ReviewState.Pending },
                OverriddenState = ReviewState.Approved,
                OverriddenBy = _overriderId
            }
        );

        var item = _subject.Get(1, 50, null).Data.Single();

        item.State.Should().Be(ReviewState.Approved);
        item.Overridden.Should().BeTrue();
        item.OverriddenBy.Should().Be("WO2.Kendrick.D");
        item.ColorKey.Should().Be("cocp");
    }
}
