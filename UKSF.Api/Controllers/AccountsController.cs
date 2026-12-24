using System.Globalization;
using Fido2NetLib;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Driver;
using NameCase;
using UKSF.Api.Core;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Mappers;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Queries;
using UKSF.Api.Core.Services;
using UKSF.Api.Exceptions;
using UKSF.Api.Mappers;
using UKSF.Api.Models.Request;
using UKSF.Api.Models.Response;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("[controller]")]
public class AccountsController(
    IAccountContext accountContext,
    IConfirmationCodeService confirmationCodeService,
    IRanksService ranksService,
    IAccountService accountService,
    IDisplayNameService displayNameService,
    IHttpContextService httpContextService,
    ISendTemplatedEmailCommand sendTemplatedEmailCommand,
    IAccountMapper accountMapper,
    ILoginService loginService,
    IPasskeyService passkeyService,
    IPasskeyContext passkeyContext,
    IUksfLogger logger
) : ControllerBase
{
    [HttpGet]
    [Authorize]
    public Account Get()
    {
        var account = accountService.GetUserAccount();
        return accountMapper.MapToAccount(account);
    }

    [HttpGet("{id}")]
    [Authorize]
    public Account GetById([FromRoute] string id)
    {
        var account = accountContext.GetSingle(id);
        return AccountVisibility.ForViewer(accountMapper.MapToAccount(account), httpContextService.GetUserId(), httpContextService.UserHasPermission);
    }

    [HttpPost("create/passkey/options")]
    public PasskeyOptionsResponse<CredentialCreateOptions> CreatePasskeyOptions([FromBody] CreateAccountPasskeyOptionsRequest request)
    {
        EnsureEmailAvailable(request.Email);

        var displayName = $"{request.FirstName.Trim().ToTitleCase()} {request.LastName.Trim().ToNameCase()}";
        return passkeyService.CreateRegistrationOptions(ObjectId.GenerateNewId().ToString(), request.Email, displayName);
    }

    [HttpPost("create")]
    public async Task<TokenResponse> Create([FromBody] CreateAccount createAccount)
    {
        EnsureEmailAvailable(createAccount.Email);
        if (string.IsNullOrEmpty(createAccount.Password) == (createAccount.Passkey == null))
        {
            throw new BadRequestException("Create the account with either a password or a passkey");
        }

        var passkey = createAccount.Passkey == null
            ? null
            : await passkeyService.VerifyRegistration(createAccount.Passkey.FlowId, createAccount.Email, createAccount.Passkey.Credential);

        DomainAccount account = new()
        {
            Id = passkey?.AccountId ?? ObjectId.GenerateNewId().ToString(),
            Email = createAccount.Email,
            Password = passkey == null ? BCrypt.Net.BCrypt.HashPassword(createAccount.Password) : null,
            Firstname = createAccount.FirstName.Trim().ToTitleCase(),
            Lastname = createAccount.LastName.Trim().ToNameCase(),
            Dob = DateTime.ParseExact($"{createAccount.DobYear}-{createAccount.DobMonth}-{createAccount.DobDay}", "yyyy-M-d", CultureInfo.InvariantCulture),
            Nation = createAccount.Nation,
            MembershipState = MembershipState.Unconfirmed
        };
        await accountContext.Add(account);
        if (passkey != null)
        {
            try
            {
                await passkeyContext.Add(passkey);
            }
            catch
            {
                await accountContext.Delete(account.Id);
                throw;
            }
        }

        await SendConfirmationCode(account);

        logger.LogAudit($"New account created: '{account.Firstname} {account.Lastname}, {account.Email}'", account.Id);

        return passkey == null ? loginService.Login(createAccount.Email, createAccount.Password) : loginService.LoginForPasskey(account.Id);
    }

    private void EnsureEmailAvailable(string email)
    {
        if (accountContext.Get(x => string.Equals(x.Email, email, StringComparison.InvariantCultureIgnoreCase)).Any())
        {
            throw new AccountAlreadyExistsException();
        }
    }

    [HttpPost("code")]
    [Authorize]
    public async Task ApplyConfirmationCode([FromBody] ApplyConfirmationCodeRequest applyConfirmationCodeRequest)
    {
        var account = accountService.GetUserAccount();
        if (account.MembershipState != MembershipState.Unconfirmed)
        {
            throw new AccountAlreadyConfirmedException();
        }

        if (!string.Equals(account.Email, applyConfirmationCodeRequest.Email, StringComparison.InvariantCultureIgnoreCase))
        {
            throw new BadRequestException("The email address does not match the signed-in account");
        }

        var code = applyConfirmationCodeRequest.Code;
        var value = await confirmationCodeService.GetConfirmationCodeValue(code);
        if (string.Equals(value, account.Email, StringComparison.InvariantCultureIgnoreCase))
        {
            await accountContext.Update(account.Id, x => x.MembershipState, MembershipState.Confirmed);
            logger.LogAudit($"Email address confirmed for {account.Id}");
            return;
        }

        await confirmationCodeService.ClearConfirmationCodes(x => string.Equals(x.Value, account.Email, StringComparison.InvariantCultureIgnoreCase));
        await SendConfirmationCode(account);
        throw new BadRequestException($"The confirmation code was invalid or expired. A new code has been sent to '{account.Email}'");
    }

    [HttpPost("resend-email-code")]
    [Authorize]
    public async Task ResendConfirmationCode()
    {
        var account = accountService.GetUserAccount();
        if (account.MembershipState != MembershipState.Unconfirmed)
        {
            throw new AccountAlreadyConfirmedException();
        }

        await confirmationCodeService.ClearConfirmationCodes(x => x.Value == account.Email);
        await SendConfirmationCode(account);
    }

    [HttpGet("members")]
    [Permissions(Roles = Permissions.Command)]
    public List<BasicAccount> GetMemberAccounts([FromQuery] bool reverse = false)
    {
        var memberAccounts = accountContext.Get(x => x.IsMember()).ToList();
        memberAccounts = memberAccounts.OrderBy(x => x.Rank, new RankComparer(ranksService)).ThenBy(x => x.Lastname).ThenBy(x => x.Firstname).ToList();
        if (reverse)
        {
            memberAccounts.Reverse();
        }

        return memberAccounts.Select(x => new BasicAccount { Id = x.Id, DisplayName = displayNameService.GetDisplayName(x) }).ToList();
    }

    [HttpGet("active")]
    [Permissions(Roles = Permissions.Command)]
    public List<BasicAccount> GetActiveAccounts([FromQuery] bool reverse = false)
    {
        var memberAccounts = accountContext.Get(x => x.IsMember() || x.IsCandidate()).ToList();
        memberAccounts = memberAccounts.OrderBy(x => x.Rank, new RankComparer(ranksService)).ThenBy(x => x.Lastname).ThenBy(x => x.Firstname).ToList();
        if (reverse)
        {
            memberAccounts.Reverse();
        }

        return memberAccounts.Select(x => new BasicAccount { Id = x.Id, DisplayName = displayNameService.GetDisplayName(x) }).ToList();
    }

    [HttpGet("roster")]
    [Authorize]
    public IEnumerable<RosterAccount> GetRosterAccounts()
    {
        var accounts = accountContext.Get(x => x.IsMember());
        var accountObjects = accounts.OrderBy(x => x.Rank, new RankComparer(ranksService))
                                     .ThenBy(x => x.Lastname)
                                     .ThenBy(x => x.Firstname)
                                     .Select(x => new RosterAccount
                                         {
                                             Id = x.Id,
                                             Nation = x.Nation,
                                             Rank = x.Rank,
                                             RoleAssignment = x.RoleAssignment,
                                             UnitAssignment = x.UnitAssignment,
                                             Name = $"{x.Lastname}, {x.Firstname}"
                                         }
                                     );
        return accountObjects;
    }

    [HttpGet("exists")]
    public bool CheckUsernameOrEmailExists([FromQuery] string check)
    {
        return accountContext.Get().Any(x => string.Equals(x.Email, check, StringComparison.InvariantCultureIgnoreCase));
    }

    [HttpPut("name")]
    [Authorize]
    public async Task ChangeName([FromBody] ChangeName changeName)
    {
        var account = accountService.GetUserAccount();
        var firstName = changeName.FirstName.Trim().ToTitleCase();
        var lastName = changeName.LastName.Trim().ToNameCase();

        await accountContext.Update(account.Id, Builders<DomainAccount>.Update.Set(x => x.Firstname, firstName).Set(x => x.Lastname, lastName));
        logger.LogAudit($"{account.Lastname}, {account.Firstname} changed their name to {lastName}, {firstName}");
    }

    [HttpPut("password")]
    [Authorize]
    public async Task ChangePassword([FromBody] ChangePasswordRequest changePasswordRequest)
    {
        var contextId = httpContextService.GetUserId();
        var storedPassword = accountContext.GetSingle(contextId)?.Password;
        if (changePasswordRequest.CurrentPassword != null &&
            !string.IsNullOrEmpty(storedPassword) &&
            !BCrypt.Net.BCrypt.Verify(changePasswordRequest.CurrentPassword, storedPassword))
        {
            throw new BadRequestException("That is not your current password");
        }

        await accountContext.Update(contextId, x => x.Password, BCrypt.Net.BCrypt.HashPassword(changePasswordRequest.Password));
        logger.LogAudit($"Password changed for {contextId}");
    }

    [HttpPut("{id}/updatesetting")]
    [Authorize]
    public async Task<AccountSettings> UpdateSetting([FromRoute] string id, [FromBody] AccountSettings settings)
    {
        var contextId = httpContextService.GetUserId();
        if (!string.IsNullOrEmpty(id) && id != contextId && !httpContextService.UserHasPermission(Permissions.Admin))
        {
            throw new AccessDeniedException();
        }

        var account = string.IsNullOrEmpty(id) ? accountService.GetUserAccount() : accountContext.GetSingle(id);
        await accountContext.Update(account.Id, Builders<DomainAccount>.Update.Set(x => x.Settings, settings));
        logger.LogAudit($"Account settings updated: {account.Settings.Changes(settings)}");

        return accountContext.GetSingle(account.Id).Settings;
    }

    private async Task SendConfirmationCode(DomainAccount account)
    {
        var code = await confirmationCodeService.CreateConfirmationCode(account.Email);
        await sendTemplatedEmailCommand.ExecuteAsync(
            new SendTemplatedEmailCommandArgs(
                account.Email,
                "UKSF Account Confirmation",
                TemplatedEmailNames.AccountConfirmationTemplate,
                new Dictionary<string, string> { { "code", code } }
            )
        );
    }
}
