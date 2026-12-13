using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Exceptions;
using UKSF.Api.Extensions;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class LoginServiceImpersonationStopTests
{
    private readonly Mock<IAccountContext> _mockAccountContext;
    private readonly Mock<IHttpContextService> _mockHttpContextService;
    private readonly Mock<IPermissionsService> _mockPermissionsService;
    private readonly ILoginService _subject;

    public LoginServiceImpersonationStopTests()
    {
        _mockAccountContext = new Mock<IAccountContext>();
        _mockPermissionsService = new Mock<IPermissionsService>();
        _mockHttpContextService = new Mock<IHttpContextService>();

        typeof(AuthExtensions).GetProperty(nameof(AuthExtensions.SecurityKey), BindingFlags.Public | BindingFlags.Static)!.SetValue(
            null,
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes("test-key-that-is-definitely-long-enough-for-hmac-sha-256-algorithm-minimum-128-bits!"))
        );

        _subject = new LoginService(_mockAccountContext.Object, _mockPermissionsService.Object, _mockHttpContextService.Object);
    }

    [Fact]
    public void LoginForImpersonationStop_ValidImpersonation_ShouldReturnNormalTokenForOriginalAccount()
    {
        var superadminId = ObjectId.GenerateNewId().ToString();
        var impersonatedId = ObjectId.GenerateNewId().ToString();
        var superadmin = new DomainAccount { Id = superadminId, Email = "superadmin@example.com" };

        _mockHttpContextService.Setup(x => x.GetUserId()).Returns(impersonatedId);
        _mockHttpContextService.Setup(x => x.GetImpersonatingUserId()).Returns(superadminId);
        _mockHttpContextService.Setup(x => x.HasImpersonationExpired()).Returns(false);
        _mockAccountContext.Setup(x => x.GetSingle(superadminId)).Returns(superadmin);
        _mockPermissionsService.Setup(x => x.GrantPermissions(superadmin)).Returns(new HashSet<string> { Permissions.Superadmin, Permissions.Admin });

        var result = _subject.LoginForImpersonationStop();

        var token = new JwtSecurityTokenHandler().ReadJwtToken(result.Token);
        token.Claims.First(c => c.Type == ClaimTypes.Sid).Value.Should().Be(superadminId);
        token.Claims.Should().NotContain(c => c.Type == UksfClaimTypes.ImpersonatingUserId);
        token.ValidTo.Should().BeCloseTo(DateTime.UtcNow.AddDays(15), TimeSpan.FromMinutes(1));
        token.Claims.First(c => c.Type == ClaimTypes.Email).Value.Should().Be("superadmin@example.com");
        token.Claims.Where(c => c.Type == ClaimTypes.Role).Select(c => c.Value).Should().Contain(Permissions.Superadmin);
    }

    [Fact]
    public void LoginForImpersonationStop_WithoutImpersonationClaim_ShouldThrowBadRequest()
    {
        _mockHttpContextService.Setup(x => x.GetImpersonatingUserId()).Returns((string)null);

        var act = () => _subject.LoginForImpersonationStop();

        act.Should().Throw<BadRequestException>().WithMessage("Not currently impersonating").Which.StatusCode.Should().Be(400);
    }

    [Fact]
    public void LoginForImpersonationStop_MissingOriginalAccount_ShouldThrowBadRequest()
    {
        var superadminId = ObjectId.GenerateNewId().ToString();
        _mockHttpContextService.Setup(x => x.GetImpersonatingUserId()).Returns(superadminId);
        _mockHttpContextService.Setup(x => x.HasImpersonationExpired()).Returns(false);
        _mockAccountContext.Setup(x => x.GetSingle(superadminId)).Returns((DomainAccount)null);

        var act = () => _subject.LoginForImpersonationStop();

        act.Should().Throw<BadRequestException>().WithMessage($"No user found with id {superadminId}").Which.StatusCode.Should().Be(400);
    }

    [Fact]
    public void LoginForImpersonationStop_OriginalAccountWithoutSuperadmin_ShouldThrowAccessDenied()
    {
        var superadminId = ObjectId.GenerateNewId().ToString();
        var account = new DomainAccount { Id = superadminId, Email = "former@example.com" };
        _mockHttpContextService.Setup(x => x.GetImpersonatingUserId()).Returns(superadminId);
        _mockHttpContextService.Setup(x => x.HasImpersonationExpired()).Returns(false);
        _mockAccountContext.Setup(x => x.GetSingle(superadminId)).Returns(account);
        _mockPermissionsService.Setup(x => x.GrantPermissions(account)).Returns(new HashSet<string> { Permissions.Admin });

        var act = () => _subject.LoginForImpersonationStop();

        act.Should().Throw<AccessDeniedException>().Which.StatusCode.Should().Be(403);
    }

    [Fact]
    public void LoginForImpersonationStop_ExpiredImpersonation_ShouldThrowTokenRefreshFailed()
    {
        var superadminId = ObjectId.GenerateNewId().ToString();
        _mockHttpContextService.Setup(x => x.GetImpersonatingUserId()).Returns(superadminId);
        _mockHttpContextService.Setup(x => x.HasImpersonationExpired()).Returns(true);

        var act = () => _subject.LoginForImpersonationStop();

        act.Should().Throw<TokenRefreshFailedException>().WithMessage("Impersonation session expired");
    }
}
