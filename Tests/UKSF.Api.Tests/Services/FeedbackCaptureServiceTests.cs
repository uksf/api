using System;
using System.Reflection;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Moq;
using UKSF.Api.Context;
using UKSF.Api.Controllers;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Domain;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class FeedbackCaptureServiceTests
{
    private readonly Mock<IFeedbackCaptureContext> _captures = new();
    private readonly Mock<IHttpContextService> _http = new();
    private readonly Mock<IVariablesService> _variables = new();
    private readonly FeedbackCaptureService _subject;

    public FeedbackCaptureServiceTests()
    {
        _http.Setup(x => x.IsUserAuthenticated()).Returns(true);
        _http.Setup(x => x.GetUserId()).Returns("session-id");
        _http.Setup(x => x.GetImpersonatingUserId()).Returns((string)null);
        _variables.Setup(x => x.GetVariable(FeedbackCaptureLimits.AccountIdsVariable))
                  .Returns(new DomainVariableItem { Key = FeedbackCaptureLimits.AccountIdsVariable, Item = "real-id" });
        _subject = new FeedbackCaptureService(_captures.Object, _variables.Object, _http.Object);
    }

    [Fact]
    public void Allowed_uses_the_real_account()
    {
        _http.Setup(x => x.GetUserId()).Returns("real-id");

        _subject.Allowed().Should().BeTrue();
    }

    [Fact]
    public void Allowed_is_false_when_the_list_is_missing()
    {
        _http.Setup(x => x.GetUserId()).Returns("real-id");
        _variables.Setup(x => x.GetVariable(FeedbackCaptureLimits.AccountIdsVariable)).Returns(new DomainVariableItem());

        _subject.Allowed().Should().BeFalse();
    }

    [Fact]
    public async Task Create_stores_the_impersonator_not_the_session_account()
    {
        _http.Setup(x => x.GetUserId()).Returns("session-id");
        _http.Setup(x => x.GetImpersonatingUserId()).Returns("real-id");
        _http.Setup(x => x.HasImpersonationExpired()).Returns(false);
        DomainFeedbackCapture stored = null;
        _captures.Setup(x => x.Add(It.IsAny<DomainFeedbackCapture>())).Callback<DomainFeedbackCapture>(capture => stored = capture).Returns(Task.CompletedTask);

        var id = await _subject.Create(Valid());

        stored.Should().NotBeNull();
        stored.AccountId.Should().Be("real-id");
        stored.Id.Should().Be(id);
        stored.Status.Should().Be("queued");
    }

    [Fact]
    public async Task Create_denies_an_impersonator_who_is_not_listed_even_if_the_session_is()
    {
        _http.Setup(x => x.GetUserId()).Returns("real-id");
        _http.Setup(x => x.GetImpersonatingUserId()).Returns("other-id");
        _http.Setup(x => x.HasImpersonationExpired()).Returns(false);

        var act = () => _subject.Create(Valid());

        await act.Should().ThrowAsync<AccessDeniedException>();
        _captures.Verify(x => x.Add(It.IsAny<DomainFeedbackCapture>()), Times.Never);
    }

    [Fact]
    public async Task List_read_and_resolve_deny_an_unlisted_account()
    {
        _http.Setup(x => x.GetUserId()).Returns("other-id");

        var list = () => _subject.List();
        var read = () => _subject.Read("id");
        var shot = () => _subject.Screenshot("id");
        var resolve = () => _subject.Resolve("id", new ResolveFeedbackCaptureRequest());

        list.Should().Throw<AccessDeniedException>();
        read.Should().Throw<AccessDeniedException>();
        shot.Should().Throw<AccessDeniedException>();
        await resolve.Should().ThrowAsync<AccessDeniedException>();
    }

    [Fact]
    public async Task Read_includes_the_screenshot_and_resolve_marks_the_capture()
    {
        _http.Setup(x => x.GetUserId()).Returns("real-id");
        var capture = new DomainFeedbackCapture
        {
            Id = "cap-1",
            AccountId = "real-id",
            Status = "queued",
            Route = "/home",
            Screenshot = [0x89, 0x50],
            ScreenshotContentType = "image/png",
            Pins = []
        };
        _captures.Setup(x => x.GetSingle("cap-1")).Returns(capture);
        _captures.Setup(x => x.MarkResolved("cap-1", "done")).Returns(Task.CompletedTask);

        var detail = _subject.Read("cap-1");
        var file = _subject.Screenshot("cap-1");
        var resolved = await _subject.Resolve("cap-1", new ResolveFeedbackCaptureRequest { ResolutionNote = "done" });

        detail.ScreenshotBase64.Should().Be(Convert.ToBase64String(capture.Screenshot));
        file.ContentType.Should().Be("image/png");
        file.Bytes.Should().Equal(capture.Screenshot);
        resolved.Status.Should().Be("resolved");
        resolved.ResolutionNote.Should().Be("done");
    }

    [Fact]
    public void Missing_capture_is_not_found()
    {
        _http.Setup(x => x.GetUserId()).Returns("real-id");
        _captures.Setup(x => x.GetSingle("missing")).Returns((DomainFeedbackCapture)null);

        var act = () => _subject.Read("missing");

        act.Should().Throw<NotFoundException>().WithMessage("*feedback capture*");
    }

    [Fact]
    public void Controller_requires_an_authenticated_caller()
    {
        typeof(FeedbackCapturesController).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        var controller = new FeedbackCapturesController(_subject, _http.Object);
        _http.Setup(x => x.IsUserAuthenticated()).Returns(false);

        var act = () => controller.Allowed();

        act.Should().Throw<UnauthorizedException>();
    }

    private static CreateFeedbackCaptureRequest Valid()
    {
        return new CreateFeedbackCaptureRequest
        {
            Route = "/home",
            Viewport = new FeedbackViewportRequest
            {
                Width = 800,
                Height = 600,
                DevicePixelRatio = 1
            },
            AppVersion = "12",
            ContentType = "image/png",
            ScreenshotBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==",
            Pins =
            [
                new FeedbackPinRequest
                {
                    N = 1,
                    Kind = "area",
                    Comment = "Spacing",
                    ViewportBox = new FeedbackBoxRequest
                    {
                        X = 0,
                        Y = 0,
                        Width = 10,
                        Height = 10
                    },
                    PageBox = new FeedbackBoxRequest
                    {
                        X = 0,
                        Y = 0,
                        Width = 10,
                        Height = 10
                    }
                }
            ]
        };
    }
}
