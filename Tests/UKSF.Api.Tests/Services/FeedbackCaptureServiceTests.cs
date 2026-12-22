using System;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Domain;
using UKSF.Api.Models.Request;
using UKSF.Api.Models.Response;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class FeedbackCaptureServiceTests
{
    private const string CaptureId = "65a000000000000000000001";
    private readonly Mock<IFeedbackCaptureContext> _captures = new();
    private readonly Mock<IHttpContextService> _http = new();
    private readonly Mock<IVariablesService> _variables = new();
    private readonly FeedbackCaptureService _subject;

    public FeedbackCaptureServiceTests()
    {
        _http.Setup(x => x.IsUserAuthenticated()).Returns(true);
        _http.Setup(x => x.GetUserId()).Returns("real-id");
        _http.Setup(x => x.GetImpersonatingUserId()).Returns((string)null);
        _variables.Setup(x => x.GetVariable(FeedbackCaptureLimits.AccountIdsVariable))
                  .Returns(new DomainVariableItem { Key = FeedbackCaptureLimits.AccountIdsVariable, Item = "real-id" });
        _subject = new FeedbackCaptureService(_captures.Object, _variables.Object, _http.Object);
    }

    [Fact]
    public void Allowed_is_true_for_a_listed_account()
    {
        _subject.Allowed().Should().BeTrue();
    }

    [Fact]
    public void Allowed_is_false_when_the_list_is_missing()
    {
        _variables.Setup(x => x.GetVariable(FeedbackCaptureLimits.AccountIdsVariable)).Returns(new DomainVariableItem());

        _subject.Allowed().Should().BeFalse();
    }

    [Fact]
    public async Task Create_stores_the_impersonator_not_the_session_account()
    {
        _http.Setup(x => x.GetUserId()).Returns("session-id");
        _http.Setup(x => x.GetImpersonatingUserId()).Returns("real-id");
        DomainFeedbackCapture stored = null;
        _captures.Setup(x => x.Add(It.IsAny<DomainFeedbackCapture>())).Callback<DomainFeedbackCapture>(capture => stored = capture).Returns(Task.CompletedTask);

        var id = await _subject.Create(FeedbackCaptureFixture.Request());

        stored.Should().NotBeNull();
        stored.AccountId.Should().Be("real-id");
        stored.Id.Should().Be(id);
        stored.Status.Should().Be("queued");
    }

    [Fact]
    public void List_keeps_the_stored_order_and_maps_each_capture()
    {
        var newer = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        var older = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _captures.Setup(x => x.NewestFirstWithoutScreenshots())
                 .Returns(
                     [
                         new DomainFeedbackCapture
                         {
                             Id = "newer",
                             CreatedAt = newer,
                             Status = "queued",
                             Route = "/home",
                             AppVersion = "12",
                             Pins = [new DomainFeedbackPin(), new DomainFeedbackPin()]
                         },
                         new DomainFeedbackCapture
                         {
                             Id = "older",
                             CreatedAt = older,
                             Status = "resolved",
                             Route = "/units",
                             AppVersion = "11",
                             Pins = [new DomainFeedbackPin()],
                             ResolutionNote = "fixed"
                         }
                     ]
                 );

        _subject.List()
                .Should()
                .Equal(
                    new FeedbackCaptureSummaryResponse("newer", newer, "queued", "/home", "12", 2, null),
                    new FeedbackCaptureSummaryResponse("older", older, "resolved", "/units", "11", 1, "fixed")
                );
    }

    [Fact]
    public async Task Resolve_marks_the_capture_and_returns_the_note()
    {
        _captures.Setup(x => x.GetSingle(CaptureId)).Returns(new DomainFeedbackCapture { Id = CaptureId, Status = "queued" });

        var resolved = await _subject.Resolve(CaptureId, new ResolveFeedbackCaptureRequest { ResolutionNote = "done" });

        _captures.Verify(x => x.MarkResolved(CaptureId, "done"), Times.Once);
        resolved.Status.Should().Be("resolved");
        resolved.ResolutionNote.Should().Be("done");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    public void Malformed_id_is_not_found_without_a_database_read(string id)
    {
        var act = () => _subject.Read(id);

        act.Should().Throw<NotFoundException>().WithMessage("feedback capture not found");
        _captures.Verify(x => x.GetSingle(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void Missing_capture_is_not_found()
    {
        _captures.Setup(x => x.GetSingle(CaptureId)).Returns((DomainFeedbackCapture)null);

        var act = () => _subject.Read(CaptureId);

        act.Should().Throw<NotFoundException>().WithMessage("feedback capture not found");
    }
}
