using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public class AccountsTrainingControllerTests
{
    [Fact]
    public void Every_endpoint_requires_command_permission()
    {
        var classAttribute = typeof(AccountsTrainingController).GetCustomAttribute<PermissionsAttribute>();
        classAttribute.Should().NotBeNull();
        classAttribute!.Roles.Should().Be(Permissions.Command);

        typeof(AccountsTrainingController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                                          .SelectMany(method => method.GetCustomAttributes<AuthorizeAttribute>())
                                          .Should()
                                          .BeEmpty();
    }

    [Fact]
    public void GetAccountTrainings_returns_held_training_ids_for_the_requested_accounts_only()
    {
        List<DomainAccount> accounts =
        [
            new() { Id = "a", Trainings = ["t1", "t2"] }, new() { Id = "b", Trainings = null }, new() { Id = "c", Trainings = ["t3"] }
        ];
        var accountContext = new Mock<IAccountContext>();
        accountContext.Setup(x => x.Get(It.IsAny<Func<DomainAccount, bool>>())).Returns<Func<DomainAccount, bool>>(predicate => accounts.Where(predicate));
        var subject = new AccountsTrainingController(new Mock<IUpdateAccountTrainingCommandHandler>().Object, accountContext.Object);

        var result = subject.GetAccountTrainings(["a", "b"]).ToList();

        result.Should().BeEquivalentTo([new AccountTrainings("a", ["t1", "t2"]), new AccountTrainings("b", [])]);
    }
}
