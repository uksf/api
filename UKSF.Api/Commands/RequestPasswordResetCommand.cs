using Microsoft.Extensions.Options;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Queries;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Commands;

public interface IRequestPasswordResetCommand
{
    Task ExecuteAsync(RequestPasswordResetCommandArgs args);
}

public class RequestPasswordResetCommandArgs(string email)
{
    public string Email { get; } = email;
}

public class RequestPasswordResetCommand(
    IAccountContext accountContext,
    IConfirmationCodeService confirmationCodeService,
    ISendTemplatedEmailCommand sendTemplatedEmailCommand,
    IUksfLogger logger,
    IOptions<AppSettings> appSettings
) : IRequestPasswordResetCommand
{
    public async Task ExecuteAsync(RequestPasswordResetCommandArgs args)
    {
        var account = accountContext.GetSingle(x => string.Equals(x.Email, args.Email, StringComparison.InvariantCultureIgnoreCase));
        if (account == null)
        {
            return;
        }

        var code = await confirmationCodeService.CreateConfirmationCode(account.Id);
        var url = appSettings.Value.WebLink($"login?reset={code}");
        await sendTemplatedEmailCommand.ExecuteAsync(
            new SendTemplatedEmailCommandArgs(
                account.Email,
                "UKSF Password Reset",
                TemplatedEmailNames.ResetPasswordTemplate,
                new Dictionary<string, string> { { "reset", url } }
            )
        );

        logger.LogAudit($"Password reset request made for {account.Id}", account.Id);
    }
}
