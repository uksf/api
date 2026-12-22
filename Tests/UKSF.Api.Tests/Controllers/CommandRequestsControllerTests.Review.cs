using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public partial class CommandRequestsControllerTests
{
    [Fact]
    public async Task UpdateRequestReview_WhenVoteResolves_DoesNotEmitIntermediateReviewStateAudit()
    {
        var request = new DomainCommandRequest
        {
            Id = "req1",
            Type = CommandRequestType.Loa,
            DisplayRecipient = "Cpl Bridg",
            Reviews = new Dictionary<string, ReviewState> { { "actor1", ReviewState.Pending } }
        };
        _mockCommandRequestContext.Setup(x => x.GetSingle("req1")).Returns(request);
        _mockCommandRequestService.Setup(x => x.GetReviewState("req1", "actor1")).Returns(ReviewState.Pending);
        _mockCommandRequestService.Setup(x => x.CommitReview(request, "actor1", ReviewState.Approved)).ReturnsAsync(true);
        _mockCommandRequestService.Setup(x => x.IsRequestApproved(It.IsAny<DomainCommandRequest>())).Returns(true);
        _mockAccountService.Setup(x => x.GetUserAccount()).Returns(new DomainAccount { Id = "actor1" });

        await _subject.UpdateRequestReview("req1", new UpdateCommandReviewRequest { ReviewState = ReviewState.Approved, Overriden = false });

        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("Review state of") && s.Contains("updated to")), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task UpdateRequestReview_WhenVoteDoesNotResolve_StillEmitsIntermediateAudit()
    {
        var request = new DomainCommandRequest
        {
            Id = "req1",
            Type = CommandRequestType.Loa,
            DisplayRecipient = "Cpl Bridg",
            Reviews = new Dictionary<string, ReviewState> { { "actor1", ReviewState.Pending }, { "other", ReviewState.Pending } }
        };
        _mockCommandRequestContext.Setup(x => x.GetSingle("req1")).Returns(request);
        _mockCommandRequestService.Setup(x => x.GetReviewState("req1", "actor1")).Returns(ReviewState.Pending);
        _mockCommandRequestService.Setup(x => x.IsRequestApproved(It.IsAny<DomainCommandRequest>())).Returns(false);
        _mockCommandRequestService.Setup(x => x.IsRequestRejected(It.IsAny<DomainCommandRequest>())).Returns(false);
        _mockAccountService.Setup(x => x.GetUserAccount()).Returns(new DomainAccount { Id = "actor1" });
        _mockDisplayNameService.Setup(x => x.GetDisplayName(It.IsAny<DomainAccount>())).Returns("Tim");

        await _subject.UpdateRequestReview("req1", new UpdateCommandReviewRequest { ReviewState = ReviewState.Approved, Overriden = false });

        _mockLogger.Verify(
            x => x.LogAudit(It.Is<string>(s => s.Contains("Review state of") && s.Contains("Tim") && s.Contains("updated to")), It.IsAny<string>()),
            Times.Once
        );
    }

    [Fact]
    public void Get_PopulatesIconKeyAndColorKey_PerType()
    {
        var promotion = new DomainCommandRequest
        {
            Id = "p1",
            Type = CommandRequestType.Promotion,
            Reviews = new Dictionary<string, ReviewState> { { "actor", ReviewState.Pending } }
        };
        var loa = new DomainCommandRequest
        {
            Id = "l1",
            Type = CommandRequestType.Loa,
            Reviews = new Dictionary<string, ReviewState> { { "actor", ReviewState.Pending } }
        };
        _mockCommandRequestContext.Setup(x => x.Get()).Returns(new[] { promotion, loa });
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("actor");
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<string>())).Returns(new DomainUnit { Members = new List<string> { "actor" } });
        _mockVariablesContext.Setup(x => x.GetSingle("UNIT_ID_PERSONNEL")).Returns(new DomainVariableItem { Item = "unit1" });

        var result = _subject.Get();

        var p = result.MyRequests.First(x => x.Data.Type == CommandRequestType.Promotion);
        p.IconKey.Should().Be(Icons.Promotion);
        p.ColorKey.Should().Be("promotion");

        var l = result.MyRequests.First(x => x.Data.Type == CommandRequestType.Loa);
        l.IconKey.Should().Be(Icons.Loa);
        l.ColorKey.Should().Be("loa");
    }
}
