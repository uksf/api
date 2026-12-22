using FluentAssertions;
using Moq;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class FeedbackCaptureAccessTests
{
    private readonly Mock<IHttpContextService> _http = new();
    private readonly Mock<IVariablesService> _variables = new();

    public FeedbackCaptureAccessTests()
    {
        _http.Setup(x => x.IsUserAuthenticated()).Returns(true);
        _http.Setup(x => x.GetUserId()).Returns("session-id");
        _http.Setup(x => x.GetImpersonatingUserId()).Returns((string)null);
        _http.Setup(x => x.HasImpersonationExpired()).Returns(false);
    }

    [Fact]
    public void Missing_variable_allows_nobody()
    {
        _variables.Setup(x => x.GetVariable(FeedbackCaptureLimits.AccountIdsVariable))
                  .Returns(new DomainVariableItem { Key = FeedbackCaptureLimits.AccountIdsVariable });

        FeedbackCaptureAccess.MayCapture(_variables.Object, "session-id").Should().BeFalse();
    }

    [Fact]
    public void Empty_variable_allows_nobody()
    {
        SetList("");

        FeedbackCaptureAccess.MayCapture(_variables.Object, "session-id").Should().BeFalse();
    }

    [Fact]
    public void Whitespace_ids_allow_nobody()
    {
        SetList(" ,  ");

        FeedbackCaptureAccess.MayCapture(_variables.Object, "session-id").Should().BeFalse();
    }

    [Fact]
    public void Listed_account_may_capture()
    {
        SetList("other, session-id");

        FeedbackCaptureAccess.MayCapture(_variables.Object, "session-id").Should().BeTrue();
    }

    [Fact]
    public void Unlisted_account_may_not_capture()
    {
        SetList("other");

        FeedbackCaptureAccess.MayCapture(_variables.Object, "session-id").Should().BeFalse();
    }

    [Fact]
    public void Real_account_is_the_session_when_not_impersonating()
    {
        FeedbackCaptureAccess.RealAccountId(_http.Object).Should().Be("session-id");
    }

    [Fact]
    public void Real_account_is_the_impersonator_so_a_listed_user_does_not_lose_access()
    {
        _http.Setup(x => x.GetImpersonatingUserId()).Returns("tim-id");
        SetList("tim-id");

        FeedbackCaptureAccess.RealAccountId(_http.Object).Should().Be("tim-id");
        FeedbackCaptureAccess.MayCapture(_variables.Object, FeedbackCaptureAccess.RealAccountId(_http.Object)).Should().BeTrue();
    }

    [Fact]
    public void Impersonating_a_listed_account_does_not_grant_access()
    {
        _http.Setup(x => x.GetUserId()).Returns("tim-id");
        _http.Setup(x => x.GetImpersonatingUserId()).Returns("other-id");
        SetList("tim-id");

        var accountId = FeedbackCaptureAccess.RealAccountId(_http.Object);

        accountId.Should().Be("other-id");
        FeedbackCaptureAccess.MayCapture(_variables.Object, accountId).Should().BeFalse();
    }

    [Fact]
    public void Unauthenticated_caller_is_rejected()
    {
        _http.Setup(x => x.IsUserAuthenticated()).Returns(false);

        var act = () => FeedbackCaptureAccess.RealAccountId(_http.Object);

        act.Should().Throw<UnauthorizedException>();
    }

    [Fact]
    public void Expired_impersonation_is_rejected()
    {
        _http.Setup(x => x.GetImpersonatingUserId()).Returns("tim-id");
        _http.Setup(x => x.HasImpersonationExpired()).Returns(true);

        var act = () => FeedbackCaptureAccess.RealAccountId(_http.Object);

        act.Should().Throw<UnauthorizedException>().WithMessage("Impersonation session expired");
    }

    [Fact]
    public void A_variable_that_is_not_text_allows_nobody()
    {
        SetList(new[] { "session-id" });
        FeedbackCaptureAccess.MayCapture(_variables.Object, "session-id").Should().BeFalse();

        SetList(42);
        FeedbackCaptureAccess.MayCapture(_variables.Object, "session-id").Should().BeFalse();
    }

    private void SetList(object item)
    {
        _variables.Setup(x => x.GetVariable(FeedbackCaptureLimits.AccountIdsVariable))
                  .Returns(new DomainVariableItem { Key = FeedbackCaptureLimits.AccountIdsVariable, Item = item });
    }
}
