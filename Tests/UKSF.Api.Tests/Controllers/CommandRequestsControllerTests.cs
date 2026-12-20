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
    private readonly Mock<ICommandRequestService> _mockCommandRequestService = new();
    private readonly Mock<ICommandRequestCompletionService> _mockCommandRequestCompletionService = new();
    private readonly Mock<IHttpContextService> _mockHttpContextService = new();
    private readonly Mock<IUnitsContext> _mockUnitsContext = new();
    private readonly Mock<ICommandRequestContext> _mockCommandRequestContext = new();
    private readonly Mock<IDisplayNameService> _mockDisplayNameService = new();
    private readonly Mock<INotificationsService> _mockNotificationsService = new();
    private readonly Mock<IVariablesContext> _mockVariablesContext = new();
    private readonly Mock<IAccountService> _mockAccountService = new();
    private readonly Mock<IUksfLogger> _mockLogger = new();
    private readonly Mock<IAccountContext> _mockAccountContext = new();
    private readonly Mock<IRanksService> _mockRanksService = new();
    private readonly Mock<ILoaService> _mockLoaService = new();
    private readonly Mock<IChainOfCommandService> _mockChainOfCommandService = new();
    private readonly Mock<IMedicAttachmentService> _mockMedicAttachmentService = new();
    private readonly CommandRequestsController _subject;

    private readonly string _requesterId = ObjectId.GenerateNewId().ToString();
    private readonly string _recipientId = ObjectId.GenerateNewId().ToString();
    private readonly string _unitId = ObjectId.GenerateNewId().ToString();

    public CommandRequestsControllerTests()
    {
        _subject = new CommandRequestsController(
            _mockCommandRequestService.Object,
            _mockCommandRequestCompletionService.Object,
            _mockHttpContextService.Object,
            _mockUnitsContext.Object,
            _mockCommandRequestContext.Object,
            _mockDisplayNameService.Object,
            _mockNotificationsService.Object,
            _mockVariablesContext.Object,
            _mockAccountService.Object,
            _mockLogger.Object,
            _mockAccountContext.Object,
            _mockRanksService.Object,
            _mockLoaService.Object,
            _mockChainOfCommandService.Object,
            _mockMedicAttachmentService.Object
        );

        _mockHttpContextService.Setup(x => x.GetUserId()).Returns(_requesterId);
    }

    private DomainCommandRequest CreateTransferRequest()
    {
        return new DomainCommandRequest
        {
            Recipient = _recipientId,
            Value = _unitId,
            Reason = "Test transfer"
        };
    }

    private DomainCommandRequest CreateUnitRemovalRequest()
    {
        return new DomainCommandRequest
        {
            Recipient = _recipientId,
            Value = _unitId,
            Reason = "Test removal"
        };
    }

    private DomainCommandRequest CreateUnitRoleRequest(string position = "1iC")
    {
        return new DomainCommandRequest
        {
            Recipient = _recipientId,
            Value = _unitId,
            SecondaryValue = position,
            Reason = "Test role assignment"
        };
    }

    private DomainCommandRequest CreateRankRequest()
    {
        return new DomainCommandRequest
        {
            Recipient = _recipientId,
            Value = "Corporal",
            Reason = "Test rank change"
        };
    }

    private DomainCommandRequest CreateDischargeRequest()
    {
        return new DomainCommandRequest { Recipient = _recipientId, Reason = "Test discharge" };
    }

    private DomainCommandRequest CreateIndividualRoleRequest()
    {
        return new DomainCommandRequest
        {
            Recipient = _recipientId,
            Value = "New Role",
            Reason = "Test role change"
        };
    }

    private DomainCommandRequest CreateReinstateRequest()
    {
        return new DomainCommandRequest { Recipient = _recipientId, Reason = "Test reinstatement" };
    }

    private DomainUnit CreateUnit(string id, string name, UnitBranch branch)
    {
        return new DomainUnit
        {
            Id = id,
            Name = name,
            Branch = branch,
            Members = []
        };
    }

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
        var actorAccount = new DomainAccount { Id = "actor1" };
        _mockAccountService.Setup(x => x.GetUserAccount()).Returns(actorAccount);

        await _subject.UpdateRequestReview("req1", new UpdateCommandReviewRequest { ReviewState = ReviewState.Approved, Overriden = true });

        _mockCommandRequestService.Verify(x => x.SetRequestOverride(request, ReviewState.Approved, "actor1"), Times.Once);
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
        _mockCommandRequestCompletionService.Setup(x => x.Resolve("req1")).ThrowsAsync(new Exception("boom"));

        var act = async () => await _subject.UpdateRequestReview(
            "req1",
            new UpdateCommandReviewRequest { ReviewState = ReviewState.Approved, Overriden = true }
        );
        await Assert.ThrowsAsync<BadRequestException>(act);

        _mockCommandRequestService.Verify(x => x.ClearRequestOverride(request), Times.Once);
        _mockCommandRequestService.Verify(x => x.SetRequestOverride(It.IsAny<DomainCommandRequest>(), ReviewState.Pending, It.IsAny<string>()), Times.Never);
    }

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
