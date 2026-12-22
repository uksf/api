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
    public async Task UpdateRequestReview_WhenOverridden_CallsSetRequestOverride_NotAllReviewStates()
    {
        var existingReviews = new Dictionary<string, ReviewState> { { "r1", ReviewState.Approved }, { "r2", ReviewState.Pending } };
        var request = new DomainCommandRequest
        {
            Id = "req1",
            Type = CommandRequestType.Loa,
            DisplayRecipient = "Cpl Bridg",
            Reviews = existingReviews
        };
        _mockCommandRequestContext.Setup(x => x.GetSingle("req1")).Returns(request);
        _mockAccountService.Setup(x => x.GetUserAccount()).Returns(new DomainAccount { Id = "actor1" });
        _mockHttpContextService.Setup(x => x.UserHasPermission(Permissions.Superadmin)).Returns(true);

        await _subject.UpdateRequestReview("req1", new UpdateCommandReviewRequest { ReviewState = ReviewState.Approved, Overriden = true });

        _mockCommandRequestService.Verify(x => x.CommitOverride(request, ReviewState.Approved, "actor1"), Times.Once);
        request.Reviews.Should().BeEquivalentTo(existingReviews);
    }

    [Fact]
    public async Task UpdateRequestReview_WhenOverrideResolveFails_RollsBackViaClearRequestOverride()
    {
        var request = new DomainCommandRequest
        {
            Id = "req1",
            Type = CommandRequestType.Loa,
            DisplayRecipient = "Cpl Bridg",
            Reviews = new Dictionary<string, ReviewState> { { "r1", ReviewState.Pending } }
        };
        _mockCommandRequestContext.Setup(x => x.GetSingle("req1")).Returns(request);
        _mockAccountService.Setup(x => x.GetUserAccount()).Returns(new DomainAccount { Id = "actor1" });
        _mockHttpContextService.Setup(x => x.UserHasPermission(Permissions.Superadmin)).Returns(true);
        _mockCommandRequestService.Setup(x => x.CommitOverride(request, ReviewState.Approved, "actor1")).ReturnsAsync(true);
        _mockCommandRequestCompletionService.Setup(x => x.ApplyCommitted("req1")).ThrowsAsync(new Exception("boom"));
        var act = async () => await _subject.UpdateRequestReview(
            "req1",
            new UpdateCommandReviewRequest { ReviewState = ReviewState.Approved, Overriden = true }
        );
        await Assert.ThrowsAsync<BadRequestException>(act);

        _mockCommandRequestService.Verify(x => x.ClearRequestOverride(request), Times.Once);
        _mockCommandRequestService.Verify(x => x.SetRequestOverride(It.IsAny<DomainCommandRequest>(), ReviewState.Pending, It.IsAny<string>()), Times.Never);
    }
}
