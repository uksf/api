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
    private readonly string _accountId = ObjectId.GenerateNewId().ToString();
    private readonly string _missionsUnitId = ObjectId.GenerateNewId().ToString();
    private readonly Mock<IChainOfCommandService> _mockChainOfCommandService = new();
    private readonly Mock<IRanksService> _mockRanksService = new();
    private readonly Mock<IRecruitmentService> _mockRecruitmentService = new();
    private readonly Mock<IUnitsContext> _mockUnitsContext = new();
    private readonly Mock<IVariablesService> _mockVariablesService = new();

    private readonly PermissionsService _permissionsService;
    private readonly string _personnelUnitId = ObjectId.GenerateNewId().ToString();

    public PermissionsServiceTests()
    {
        _mockVariablesService.Setup(x => x.GetVariable("PERMISSIONS_NCO_RANK")).Returns(new DomainVariableItem { Item = "Corporal" });
        _mockVariablesService.Setup(x => x.GetVariable("UNIT_ID_PERSONNEL")).Returns(new DomainVariableItem { Item = _personnelUnitId });
        _mockVariablesService.Setup(x => x.GetVariable("TESTER_ACCOUNT_IDS")).Returns(new DomainVariableItem { Item = "" });
        _mockVariablesService.Setup(x => x.GetVariable("UNIT_ID_MISSIONS")).Returns(new DomainVariableItem { Item = _missionsUnitId });

        _mockUnitsContext.Setup(x => x.GetSingle(_personnelUnitId)).Returns(new DomainUnit { Id = _personnelUnitId, Members = [] });
        _mockUnitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns(new List<DomainUnit>());

        _permissionsService = new PermissionsService(
            _mockRanksService.Object,
            _mockUnitsContext.Object,
            _mockChainOfCommandService.Object,
            _mockRecruitmentService.Object,
            _mockVariablesService.Object
        );
    }

    private DomainAccount CreateAccount(MembershipState membershipState, bool admin = false, bool superAdmin = false, string rank = null)
    {
        return new DomainAccount
        {
            Id = _accountId,
            MembershipState = membershipState,
            Admin = admin,
            SuperAdmin = superAdmin,
            Rank = rank
        };
    }

    [Fact]
    public void GrantPermissions_Should_Grant_Command_Permission_For_Combat_Unit_Chain_Of_Command()
    {
        var account = CreateAccount(MembershipState.Member);
        _mockChainOfCommandService.Setup(x => x.MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits(account.Id)).Returns(true);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Command);
    }

    [Fact]
    public void GrantPermissions_Should_Grant_Multiple_Permissions_For_Complex_Member()
    {
        var account = CreateAccount(MembershipState.Member, rank: "Sergeant");
        _mockRanksService.Setup(x => x.IsSuperiorOrEqual("Sergeant", "Corporal")).Returns(true);
        _mockChainOfCommandService.Setup(x => x.MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits(account.Id)).Returns(true);
        _mockRecruitmentService.Setup(x => x.IsRecruiter(account)).Returns(true);

        var personnelUnit = new DomainUnit { Id = _personnelUnitId, Members = [account.Id] };
        _mockUnitsContext.Setup(x => x.GetSingle(_personnelUnitId)).Returns(personnelUnit);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Member);
        result.Should().Contain(Permissions.Command);
        result.Should().Contain(Permissions.Nco);
        result.Should().Contain(Permissions.Recruiter);
        result.Should().Contain(Permissions.Personnel);
        result.Should().NotContain(Permissions.Admin);
        result.Should().NotContain(Permissions.Superadmin);
    }

    [Fact]
    public void GrantPermissions_Should_Grant_Nco_Permission_For_NCO_Rank()
    {
        var account = CreateAccount(MembershipState.Member, rank: "Sergeant");
        _mockRanksService.Setup(x => x.IsSuperiorOrEqual("Sergeant", "Corporal")).Returns(true);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Nco);
    }

    [Fact]
    public void GrantPermissions_Should_Grant_Personnel_Permission_When_In_Personnel_Unit()
    {
        var account = CreateAccount(MembershipState.Member);
        var personnelUnit = new DomainUnit { Id = _personnelUnitId, Members = [account.Id] };
        _mockUnitsContext.Setup(x => x.GetSingle(_personnelUnitId)).Returns(personnelUnit);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Personnel);
    }

    [Fact]
    public void GrantPermissions_Should_Grant_Recruiter_Permission_When_IsRecruiter()
    {
        var account = CreateAccount(MembershipState.Member);
        _mockRecruitmentService.Setup(x => x.IsRecruiter(account)).Returns(true);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Recruiter);
    }

    [Fact]
    public void GrantPermissions_Should_Grant_RecruiterLead_Permission_When_IsRecruiterLead()
    {
        var account = CreateAccount(MembershipState.Member);
        _mockRecruitmentService.Setup(x => x.IsRecruiterLead(account)).Returns(true);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.RecruiterLead);
    }

    [Fact]
    public void GrantPermissions_Should_Grant_Servers_Permission_When_In_Missions_Unit()
    {
        var account = CreateAccount(MembershipState.Member);
        var missionsUnit = new DomainUnit { Id = _missionsUnitId, Members = [account.Id] };
        _mockUnitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns(new List<DomainUnit> { missionsUnit });

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Servers);
    }

    [Fact]
    public void GrantPermissions_Should_Grant_Tester_Permission_When_In_Tester_Account_Ids()
    {
        var account = CreateAccount(MembershipState.Member);
        _mockVariablesService.Setup(x => x.GetVariable("TESTER_ACCOUNT_IDS")).Returns(new DomainVariableItem { Item = account.Id });

        var result = _permissionsService.GrantPermissions(account);

        result.Should().Contain(Permissions.Tester);
    }

    [Fact]
    public void GrantPermissions_Should_Not_Grant_Command_Permission_For_Secondary_Unit_Chain_Of_Command()
    {
        var account = CreateAccount(MembershipState.Member);
        _mockChainOfCommandService.Setup(x => x.MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits(account.Id)).Returns(false);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().NotContain(Permissions.Command);
    }

    [Fact]
    public void GrantPermissions_Should_Not_Grant_Command_Permission_When_No_Chain_Of_Command_Position()
    {
        var account = CreateAccount(MembershipState.Member);
        _mockChainOfCommandService.Setup(x => x.MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits(account.Id)).Returns(false);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().NotContain(Permissions.Command);
    }

    [Fact]
    public void GrantPermissions_Should_Not_Grant_Nco_Permission_For_Lower_Rank()
    {
        var account = CreateAccount(MembershipState.Member, rank: "Private");
        _mockRanksService.Setup(x => x.IsSuperiorOrEqual("Private", "Corporal")).Returns(false);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().NotContain(Permissions.Nco);
    }

    [Fact]
    public void GrantPermissions_Should_Not_Grant_Nco_Permission_When_Rank_Is_Null()
    {
        var account = CreateAccount(MembershipState.Member, rank: null);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().NotContain(Permissions.Nco);
        _mockRanksService.Verify(x => x.IsSuperiorOrEqual(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void GrantPermissions_Should_Not_Grant_Personnel_Permission_When_Not_In_Personnel_Unit()
    {
        var account = CreateAccount(MembershipState.Member);
        var personnelUnit = new DomainUnit { Id = _personnelUnitId, Members = [] };
        _mockUnitsContext.Setup(x => x.GetSingle(_personnelUnitId)).Returns(personnelUnit);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().NotContain(Permissions.Personnel);
    }

    [Fact]
    public void GrantPermissions_Should_Not_Grant_Recruiter_Permissions_When_Not_Recruiter()
    {
        var account = CreateAccount(MembershipState.Member);
        _mockRecruitmentService.Setup(x => x.IsRecruiterLead(account)).Returns(false);
        _mockRecruitmentService.Setup(x => x.IsRecruiter(account)).Returns(false);

        var result = _permissionsService.GrantPermissions(account);

        result.Should().NotContain(Permissions.RecruiterLead);
        result.Should().NotContain(Permissions.Recruiter);
    }
}
