using System;
using System.Collections.Generic;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public partial class PermissionsServiceTests
{
    [Fact]
    public void GrantPermissions_Should_Not_Grant_Servers_Permission_When_Not_In_Missions_Unit()
    {
        var account = CreateAccount(MembershipState.Member);
        var missionsUnit = new DomainUnit { Id = _missionsUnitId, Members = [] };
        _mockUnitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns(new List<DomainUnit> { missionsUnit });

        var result = _permissionsService.GrantPermissions(account);

        result.Should().NotContain(Permissions.Servers);
    }

    [Fact]
    public void GrantPermissions_Should_Not_Grant_Tester_Permission_When_Not_In_Tester_Account_Ids()
    {
        var account = CreateAccount(MembershipState.Member);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().NotContain(Permissions.Tester);
    }

    [Fact]
    public void GrantPermissions_Should_Not_Throw_When_Tester_Account_Ids_Variable_Is_Missing()
    {
        var account = CreateAccount(MembershipState.Member);
        _mockVariablesService.Setup(x => x.GetVariable("TESTER_ACCOUNT_IDS")).Returns(new DomainVariableItem { Key = "TESTER_ACCOUNT_IDS", Item = null });

        var act = () => _permissionsService.GrantPermissions(account);

        act.Should().NotThrow();
        act().Should().NotContain(Permissions.Tester);
    }

    [Fact]
    public void GrantPermissions_Should_Only_Return_Base_Permissions_For_Basic_Member()
    {
        var account = CreateAccount(MembershipState.Member, rank: "Private");
        _mockRanksService.Setup(x => x.IsSuperiorOrEqual("Private", "Corporal")).Returns(false);
        _mockChainOfCommandService.Setup(x => x.MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits(account.Id)).Returns(false);
        _mockRecruitmentService.Setup(x => x.IsRecruiterLead(account)).Returns(false);
        _mockRecruitmentService.Setup(x => x.IsRecruiter(account)).Returns(false);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().HaveCount(1);
        result.Should().Contain(Permissions.Member);
        result.Should().NotContain(Permissions.Command);
        result.Should().NotContain(Permissions.Nco);
        result.Should().NotContain(Permissions.Recruiter);
        result.Should().NotContain(Permissions.RecruiterLead);
        result.Should().NotContain(Permissions.Personnel);
        result.Should().NotContain(Permissions.Servers);
        result.Should().NotContain(Permissions.Tester);
    }

    [Fact]
    public void GrantPermissions_Should_Return_All_Permissions_For_Admin_Member()
    {
        var account = CreateAccount(MembershipState.Member, true);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Member);
        result.Should().Contain(Permissions.Admin);
        result.Should().Contain(Permissions.Command);
        result.Should().Contain(Permissions.Nco);
        result.Should().Contain(Permissions.Recruiter);
        result.Should().Contain(Permissions.RecruiterLead);
        result.Should().Contain(Permissions.Personnel);
        result.Should().Contain(Permissions.Servers);
        result.Should().NotContain(Permissions.Tester);
        result.Should().NotContain(Permissions.Superadmin);
    }

    [Fact]
    public void GrantPermissions_Should_Return_Confirmed_Permission_For_Confirmed_State()
    {
        var account = CreateAccount(MembershipState.Confirmed);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Confirmed);
        result.Should().NotContain(Permissions.Member);
    }

    [Fact]
    public void GrantPermissions_Should_Return_Discharged_Permission_For_Discharged_State()
    {
        var account = CreateAccount(MembershipState.Discharged);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Discharged);
        result.Should().NotContain(Permissions.Member);
    }

    [Fact]
    public void GrantPermissions_Should_Return_Member_Permission_For_Member_State()
    {
        var account = CreateAccount(MembershipState.Member);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Member);
    }

    [Fact]
    public void GrantPermissions_Should_Return_Server_Permission_For_Server_State()
    {
        var account = CreateAccount(MembershipState.Server);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Admin);
        result.Should().NotContain(Permissions.Member);
    }

    [Fact]
    public void GrantPermissions_Should_Return_Superadmin_Permission_For_SuperAdmin_Member()
    {
        var account = CreateAccount(MembershipState.Member, true, true);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Superadmin);
        result.Should().Contain(Permissions.Admin);
        result.Should().Contain(Permissions.Member);
        result.Should().Contain(Permissions.Tester);
    }

    [Fact]
    public void GrantPermissions_Should_Grant_Tester_Permission_When_Admin_Is_In_Tester_Account_Ids()
    {
        var account = CreateAccount(MembershipState.Member, true);
        _mockVariablesService.Setup(x => x.GetVariable("TESTER_ACCOUNT_IDS")).Returns(new DomainVariableItem { Item = account.Id });

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Tester);
    }

    [Fact]
    public void GrantPermissions_Should_Not_Grant_Tester_Permission_For_Admin_Not_In_Tester_Account_Ids()
    {
        var account = CreateAccount(MembershipState.Member, true);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().NotContain(Permissions.Tester);
    }

    [Fact]
    public void GrantPermissions_Should_Return_Unconfirmed_Permission_For_Empty_State()
    {
        var account = CreateAccount(MembershipState.Empty);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Unconfirmed);
        result.Should().NotContain(Permissions.Member);
    }

    [Fact]
    public void GrantPermissions_Should_Return_Unconfirmed_Permission_For_Unconfirmed_State()
    {
        var account = CreateAccount(MembershipState.Unconfirmed);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Unconfirmed);
        result.Should().NotContain(Permissions.Member);
    }
}
