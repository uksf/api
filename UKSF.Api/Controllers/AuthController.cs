using Fido2NetLib;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Commands;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using UKSF.Api.Exceptions;
using UKSF.Api.Models.Request;
using UKSF.Api.Models.Response;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("auth")]
public class AuthController(
    ILoginService loginService,
    IPasskeyService passkeyService,
    IHttpContextService httpContextService,
    IRequestPasswordResetCommand requestPasswordResetCommand,
    IResetPasswordCommand resetPasswordCommand
) : ControllerBase
{
    [HttpGet]
    public bool IsUserAuthenticated()
    {
        return httpContextService.IsUserAuthenticated();
    }

    [HttpGet("refresh")]
    [Authorize]
    public TokenResponse RefreshToken()
    {
        var loginToken = loginService.RegenerateBearerToken();
        if (loginToken == null)
        {
            throw new TokenRefreshFailedException("Failed to refresh token");
        }

        return loginToken;
    }

    [HttpPost("login")]
    public TokenResponse Login([FromBody] LoginCredentials credentials)
    {
        return loginService.Login(credentials.Email, credentials.Password);
    }

    [HttpPost("passkey/options")]
    public PasskeyOptionsResponse<AssertionOptions> PasskeyLoginOptions()
    {
        return passkeyService.CreateLoginOptions();
    }

    [HttpPost("passkey")]
    public async Task<TokenResponse> PasskeyLogin([FromBody] PasskeyLoginRequest request)
    {
        var passkey = await passkeyService.VerifyLogin(request.FlowId, request.Credential);
        return loginService.LoginForPasskey(passkey.AccountId);
    }

    [HttpPost("passwordReset")]
    public async Task RequestPasswordReset([FromBody] RequestPasswordReset requestPasswordReset)
    {
        await requestPasswordResetCommand.ExecuteAsync(new RequestPasswordResetCommandArgs(requestPasswordReset.Email));
    }

    [HttpPost("passwordReset/{code}")]
    public async Task<TokenResponse> ResetPassword([FromRoute] string code, [FromBody] LoginCredentials credentials)
    {
        await resetPasswordCommand.ExecuteAsync(new ResetPasswordCommandArgs(credentials.Email, credentials.Password, code));
        return loginService.LoginForPasswordReset(credentials.Email);
    }

    [HttpGet("impersonate")]
    [Authorize]
    [Permissions(Permissions.Superadmin)]
    public TokenResponse Impersonate([FromQuery] string accountId)
    {
        return loginService.LoginForImpersonate(accountId);
    }

    [HttpPost("impersonate/stop")]
    [Authorize]
    public TokenResponse StopImpersonation()
    {
        return loginService.LoginForImpersonationStop();
    }
}
