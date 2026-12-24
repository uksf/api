using System;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Mappers;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public class AccountsControllerChangePasswordTests
{
    private const string AccountId = "account";
    private const string OldPassword = "old-password";
    private const string NewPassword = "new-password";
    private readonly Mock<IAccountContext> _mockAccountContext = new();
    private readonly Mock<IHttpContextService> _mockHttpContextService = new();
    private readonly AccountsController _subject;
    private string _savedHash;

    public AccountsControllerChangePasswordTests()
    {
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns(AccountId);
        _mockAccountContext.Setup(x => x.Update(AccountId, It.IsAny<Expression<Func<DomainAccount, string>>>(), It.IsAny<string>()))
                           .Callback<string, Expression<Func<DomainAccount, string>>, string>((_, _, hash) => _savedHash = hash)
                           .Returns(Task.CompletedTask);
        _subject = new AccountsController(
            _mockAccountContext.Object,
            new Mock<IConfirmationCodeService>().Object,
            new Mock<IRanksService>().Object,
            new Mock<IAccountService>().Object,
            new Mock<IDisplayNameService>().Object,
            _mockHttpContextService.Object,
            new Mock<ISendTemplatedEmailCommand>().Object,
            new Mock<IAccountMapper>().Object,
            new Mock<ILoginService>().Object,
            new Mock<IPasskeyService>().Object,
            new Mock<IPasskeyContext>().Object,
            new Mock<IUksfLogger>().Object
        );
    }

    [Theory]
    [InlineData("wrong-password")]
    [InlineData("")]
    public async Task Refuses_a_wrong_current_password(string currentPassword)
    {
        GivenStoredPassword(OldPassword);

        var act = () => _subject.ChangePassword(new ChangePasswordRequest { CurrentPassword = currentPassword, Password = NewPassword });

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("That is not your current password");
        _savedHash.Should().BeNull();
    }

    [Theory]
    [InlineData(OldPassword, OldPassword)]
    [InlineData(OldPassword, null)]
    [InlineData(null, "")]
    [InlineData(null, null)]
    public async Task Saves_the_new_password(string storedPassword, string currentPassword)
    {
        GivenStoredPassword(storedPassword);

        await _subject.ChangePassword(new ChangePasswordRequest { CurrentPassword = currentPassword, Password = NewPassword });

        BCrypt.Net.BCrypt.Verify(NewPassword, _savedHash).Should().BeTrue();
    }

    private void GivenStoredPassword(string password)
    {
        var hash = password == null ? null : BCrypt.Net.BCrypt.HashPassword(password);
        _mockAccountContext.Setup(x => x.GetSingle(AccountId)).Returns(new DomainAccount { Id = AccountId, Password = hash });
    }
}
