using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public partial class CommandRequestServiceTests
{
    [Fact]
    public void DoesEquivalentRequestExist_ShouldReturnTrue_WhenMatchingRequestExists()
    {
        var existing = new DomainCommandRequest
        {
            Recipient = "user1",
            Type = "Transfer",
            DisplayValue = "2 Section",
            DisplayFrom = "1 Section"
        };
        _mockCommandRequestContext.Setup(x => x.Get()).Returns(new List<DomainCommandRequest> { existing });

        var request = new DomainCommandRequest
        {
            Recipient = "user1",
            Type = "Transfer",
            DisplayValue = "2 Section",
            DisplayFrom = "1 Section"
        };

        _subject.DoesEquivalentRequestExist(request).Should().BeTrue();
    }

    [Fact]
    public void DoesEquivalentRequestExist_ShouldReturnFalse_WhenNoMatchingRequest()
    {
        _mockCommandRequestContext.Setup(x => x.Get()).Returns(new List<DomainCommandRequest>());

        var request = new DomainCommandRequest
        {
            Recipient = "user1",
            Type = "Transfer",
            DisplayValue = "2 Section"
        };

        _subject.DoesEquivalentRequestExist(request).Should().BeFalse();
    }

    [Fact]
    public void DoesEquivalentRequestExist_WithCustomFilter_ShouldUseFilter()
    {
        var existing = new DomainCommandRequest
        {
            Recipient = "user1",
            Type = "Transfer",
            DisplayValue = "2 Section",
            DisplayFrom = "1 Section",
            Reason = "Special"
        };
        _mockCommandRequestContext.Setup(x => x.Get()).Returns(new List<DomainCommandRequest> { existing });

        var request = new DomainCommandRequest
        {
            Recipient = "user1",
            Type = "Transfer",
            DisplayValue = "Different",
            DisplayFrom = "Different"
        };

        _subject.DoesEquivalentRequestExist(request, x => x.Reason == "Special").Should().BeTrue();
        _subject.DoesEquivalentRequestExist(request, x => x.Reason == "Other").Should().BeFalse();
    }

    [Fact]
    public void IsRequestApproved_ShouldReturnFalse_WhenRequestNotFound()
    {
        _mockCommandRequestContext.Setup(x => x.GetSingle("missing")).Returns((DomainCommandRequest)null);

        _subject.IsRequestApproved("missing").Should().BeFalse();
    }

    [Fact]
    public void IsRequestRejected_ShouldReturnFalse_WhenRequestNotFound()
    {
        _mockCommandRequestContext.Setup(x => x.GetSingle("missing")).Returns((DomainCommandRequest)null);

        _subject.IsRequestRejected("missing").Should().BeFalse();
    }

    [Fact]
    public void IsRequestApproved_WhenOverriddenStateApproved_ReturnsTrue_RegardlessOfReviews()
    {
        var request = new DomainCommandRequest
        {
            Id = "req1",
            Reviews = new Dictionary<string, ReviewState> { { "r1", ReviewState.Pending }, { "r2", ReviewState.Rejected } },
            OverriddenState = ReviewState.Approved
        };
        _mockCommandRequestContext.Setup(x => x.GetSingle("req1")).Returns(request);
        _subject.IsRequestApproved("req1").Should().BeTrue();
        _subject.IsRequestRejected("req1").Should().BeFalse();
    }

    [Fact]
    public void IsRequestRejected_WhenOverriddenStateRejected_ReturnsTrue_RegardlessOfReviews()
    {
        var request = new DomainCommandRequest
        {
            Id = "req1",
            Reviews = new Dictionary<string, ReviewState> { { "r1", ReviewState.Approved }, { "r2", ReviewState.Approved } },
            OverriddenState = ReviewState.Rejected
        };
        _mockCommandRequestContext.Setup(x => x.GetSingle("req1")).Returns(request);
        _subject.IsRequestRejected("req1").Should().BeTrue();
        _subject.IsRequestApproved("req1").Should().BeFalse();
    }

    [Fact]
    public void IsRequestApproved_WhenOverriddenStateNull_FallsBackToReviewsRule()
    {
        var request = new DomainCommandRequest
        {
            Id = "req1", Reviews = new Dictionary<string, ReviewState> { { "r1", ReviewState.Approved }, { "r2", ReviewState.Approved } }
        };
        _mockCommandRequestContext.Setup(x => x.GetSingle("req1")).Returns(request);
        _subject.IsRequestApproved("req1").Should().BeTrue();
        _subject.IsRequestRejected("req1").Should().BeFalse();
    }

    [Fact]
    public void IsRequestApproved_WhenOverriddenStatePending_FallsBackToReviewsRule()
    {
        var request = new DomainCommandRequest
        {
            Id = "req1",
            Reviews = new Dictionary<string, ReviewState> { { "r1", ReviewState.Approved }, { "r2", ReviewState.Approved } },
            OverriddenState = ReviewState.Pending
        };
        _mockCommandRequestContext.Setup(x => x.GetSingle("req1")).Returns(request);
        _subject.IsRequestApproved("req1").Should().BeTrue();
        _subject.IsRequestRejected("req1").Should().BeFalse();
    }

    [Fact]
    public void IsRequestRejected_WhenOverriddenStatePending_FallsBackToReviewsRule()
    {
        var request = new DomainCommandRequest
        {
            Id = "req1",
            Reviews = new Dictionary<string, ReviewState> { { "r1", ReviewState.Approved }, { "r2", ReviewState.Rejected } },
            OverriddenState = ReviewState.Pending
        };
        _mockCommandRequestContext.Setup(x => x.GetSingle("req1")).Returns(request);
        _subject.IsRequestRejected("req1").Should().BeTrue();
        _subject.IsRequestApproved("req1").Should().BeFalse();
    }

    [Fact]
    public async Task Add_WithExplicitReviewers_PopulatesReviewsAndNotifies()
    {
        var requester = new DomainAccount
        {
            Id = "requester1",
            Firstname = "Tim",
            Lastname = "Smith"
        };
        var recipient = new DomainAccount
        {
            Id = "rec",
            Firstname = "John",
            Lastname = "Doe"
        };
        var reviewer = new DomainAccount
        {
            Id = "a",
            Firstname = "Bob",
            Lastname = "Jones",
            Rank = "Sgt"
        };

        _mockAccountService.Setup(x => x.GetUserAccount()).Returns(requester);
        _mockAccountContext.Setup(x => x.GetSingle("rec")).Returns(recipient);
        _mockAccountContext.Setup(x => x.GetSingle("a")).Returns(reviewer);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(requester)).Returns("Tim Smith");
        _mockDisplayNameService.Setup(x => x.GetDisplayName(recipient)).Returns("John Doe");
        _mockRanksService.Setup(x => x.Sort(It.IsAny<string>(), It.IsAny<string>())).Returns(0);

        var request = new DomainCommandRequest { Recipient = "rec", Type = CommandRequestType.MedicAttachment };
        await _subject.Add(request, new HashSet<string> { "a" });

        request.Reviews.Should().ContainKey("a").WhoseValue.Should().Be(ReviewState.Pending);
        _mockNotificationsService.Verify(x => x.Add(It.Is<DomainNotification>(n => n.Owner == "a")), Times.Once);
    }
}
