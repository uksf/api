using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Mappers;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Exceptions;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public class AuthBoundaryControllerTests
{
    [Fact]
    public void UpdateFrontendVersion_requires_post_and_admin_permission()
    {
        var method = typeof(VersionController).GetMethod(nameof(VersionController.UpdateFrontendVersion));
        method.Should().NotBeNull();
        method!.GetCustomAttributes(typeof(HttpPostAttribute), false).Cast<HttpPostAttribute>().Should().ContainSingle(a => a.Template == "update");
        method.GetCustomAttributes(typeof(HttpGetAttribute), false).Should().BeEmpty();
        method.GetCustomAttributes(typeof(PermissionsAttribute), false).Cast<PermissionsAttribute>().Should().ContainSingle(a => a.Roles == Permissions.Admin);
    }

    private static (AccountsController Controller, Mock<IAccountService> AccountService, Mock<IAccountContext> AccountContext, Mock<IConfirmationCodeService>
        CodeService, Mock<ISendTemplatedEmailCommand> EmailCommand) CreateAccountsController()
    {
        var accountService = new Mock<IAccountService>();
        var accountContext = new Mock<IAccountContext>();
        var codeService = new Mock<IConfirmationCodeService>();
        var emailCommand = new Mock<ISendTemplatedEmailCommand>();
        var controller = new AccountsController(
            accountContext.Object,
            codeService.Object,
            new Mock<IRanksService>().Object,
            accountService.Object,
            new Mock<IDisplayNameService>().Object,
            new Mock<IHttpContextService>().Object,
            emailCommand.Object,
            new Mock<IAccountMapper>().Object,
            new Mock<ILoginService>().Object,
            new Mock<IPasskeyService>().Object,
            new Mock<IPasskeyContext>().Object,
            new Mock<IUksfLogger>().Object
        );
        return (controller, accountService, accountContext, codeService, emailCommand);
    }

    [Fact]
    public async Task ApplyConfirmationCode_rejects_different_email_without_clearing_codes_or_sending_email()
    {
        var (controller, accountService, _, codeService, emailCommand) = CreateAccountsController();
        accountService.Setup(x => x.GetUserAccount())
        .Returns(
            new DomainAccount
            {
                Id = "u1",
                Email = "me@example.com",
                MembershipState = MembershipState.Unconfirmed
            }
        );

        var act = () => controller.ApplyConfirmationCode(new ApplyConfirmationCodeRequest { Email = "victim@example.com", Code = "bad" });

        await act.Should().ThrowAsync<BadRequestException>();
        codeService.Verify(x => x.ClearConfirmationCodes(It.IsAny<Func<DomainConfirmationCode, bool>>()), Times.Never);
        emailCommand.Verify(x => x.ExecuteAsync(It.IsAny<SendTemplatedEmailCommandArgs>()), Times.Never);
    }

    [Fact]
    public async Task ApplyConfirmationCode_rejects_already_confirmed_account()
    {
        var (controller, accountService, _, _, _) = CreateAccountsController();
        accountService.Setup(x => x.GetUserAccount())
        .Returns(
            new DomainAccount
            {
                Id = "u1",
                Email = "me@example.com",
                MembershipState = MembershipState.Member
            }
        );

        var act = () => controller.ApplyConfirmationCode(new ApplyConfirmationCodeRequest { Email = "me@example.com", Code = "1234" });

        await act.Should().ThrowAsync<AccountAlreadyConfirmedException>();
    }

    [Fact]
    public async Task ApplyConfirmationCode_matches_email_case_insensitively()
    {
        var (controller, accountService, accountContext, codeService, _) = CreateAccountsController();
        accountService.Setup(x => x.GetUserAccount())
        .Returns(
            new DomainAccount
            {
                Id = "u1",
                Email = "Me@Example.com",
                MembershipState = MembershipState.Unconfirmed
            }
        );
        codeService.Setup(x => x.GetConfirmationCodeValue("1234")).ReturnsAsync("me@example.com");

        await controller.ApplyConfirmationCode(new ApplyConfirmationCodeRequest { Email = "ME@example.com", Code = "1234" });

        accountContext.Verify(
            x => x.Update("u1", It.IsAny<System.Linq.Expressions.Expression<Func<DomainAccount, MembershipState>>>(), MembershipState.Confirmed),
            Times.Once
        );
    }
}
