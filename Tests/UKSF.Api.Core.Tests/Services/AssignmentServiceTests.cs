using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public partial class AssignmentServiceTests
{
    private readonly Mock<IAccountContext> _mockAccountContext = new();
    private readonly Mock<IUnitsContext> _mockUnitsContext = new();
    private readonly Mock<IServiceRecordService> _mockServiceRecordService = new();
    private readonly Mock<IRanksService> _mockRanksService = new();
    private readonly Mock<IUnitsService> _mockUnitsService = new();
    private readonly Mock<IChainOfCommandService> _mockChainOfCommandService = new();
    private readonly Mock<IDisplayNameService> _mockDisplayNameService = new();
    private readonly Mock<IEventBus> _mockEventBus = new();
    private readonly AssignmentService _subject;

    private const string MemberId = "member1";

    public AssignmentServiceTests()
    {
        _subject = new AssignmentService(
            _mockAccountContext.Object,
            _mockUnitsContext.Object,
            _mockServiceRecordService.Object,
            _mockRanksService.Object,
            _mockUnitsService.Object,
            _mockChainOfCommandService.Object,
            _mockDisplayNameService.Object,
            _mockEventBus.Object
        );
    }

    private DomainAccount CreateAccount(string rank = null, string unitAssignment = null, string roleAssignment = null)
    {
        return new DomainAccount
        {
            Id = MemberId,
            Rank = rank,
            UnitAssignment = unitAssignment,
            RoleAssignment = roleAssignment,
            Firstname = "John",
            Lastname = "Doe"
        };
    }

    private DomainUnit CreateUnit(string name, UnitBranch branch = UnitBranch.Combat, string id = null)
    {
        return new DomainUnit
        {
            Id = id ?? $"unit-{name}",
            Name = name,
            Branch = branch,
            Members = new List<string>()
        };
    }

    private void SetupAccountContext(DomainAccount account)
    {
        _mockAccountContext.Setup(x => x.GetSingle(MemberId)).Returns(account);
    }

    private void SetupUnitLookup(DomainUnit unit)
    {
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>()))
                         .Returns<Func<DomainUnit, bool>>(predicate => predicate(unit) ? unit : null);
    }

    private void SetupUnitLookupFromList(params DomainUnit[] units)
    {
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>()))
                         .Returns<Func<DomainUnit, bool>>(predicate => units.FirstOrDefault(predicate));
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_No_Changes_Returns_Null()
    {
        var account = CreateAccount();
        SetupAccountContext(account);

        var result = await _subject.UpdateUnitRankAndRole(MemberId);

        result.Should().BeNull();
        _mockServiceRecordService.Verify(x => x.AddServiceRecord(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Unit_Transfer_Combat_Branch()
    {
        var account = CreateAccount(unitAssignment: "OldUnit");
        SetupAccountContext(account);
        var newUnit = CreateUnit("NewUnit", UnitBranch.Combat, "newUnitId");
        SetupUnitLookup(newUnit);
        _mockUnitsService.Setup(x => x.GetChainString(newUnit)).Returns("1 Platoon > Alpha Squad");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, unitString: "NewUnit");

        result.Should().NotBeNull();
        result.Owner.Should().Be(MemberId);
        result.Message.Should().Contain("You have been transferred to 1 Platoon > Alpha Squad");
        result.Icon.Should().Be(Icons.Promotion);
        _mockUnitsService.Verify(x => x.RemoveMember(MemberId, "OldUnit"), Times.Once);
        _mockAccountContext.Verify(x => x.Update(MemberId, It.IsAny<System.Linq.Expressions.Expression<Func<DomainAccount, string>>>(), "NewUnit"), Times.Once);
        _mockUnitsService.Verify(x => x.AddMember(MemberId, "newUnitId"), Times.Once);
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Unit_Transfer_Non_Combat_Branch_Does_Not_Update_UnitAssignment()
    {
        var account = CreateAccount(unitAssignment: "OldUnit");
        SetupAccountContext(account);
        var newUnit = CreateUnit("AuxUnit", UnitBranch.Auxiliary, "auxUnitId");
        SetupUnitLookup(newUnit);
        _mockUnitsService.Setup(x => x.GetChainString(newUnit)).Returns("Auxiliary > AuxUnit");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, unitString: "AuxUnit");

        result.Should().NotBeNull();
        result.Message.Should().Contain("You have been transferred to Auxiliary > AuxUnit");
        _mockUnitsService.Verify(x => x.RemoveMember(MemberId, "OldUnit"), Times.Never);
        _mockAccountContext.Verify(
            x => x.Update(MemberId, It.IsAny<System.Linq.Expressions.Expression<Func<DomainAccount, string>>>(), "AuxUnit"),
            Times.Never
        );
        _mockUnitsService.Verify(x => x.AddMember(MemberId, "auxUnitId"), Times.Once);
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Unit_Remove_With_Existing_Unit()
    {
        var account = CreateAccount(unitAssignment: "CurrentUnit");
        SetupAccountContext(account);
        var currentUnit = CreateUnit("CurrentUnit", UnitBranch.Combat, "currentUnitId");
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>()))
                         .Returns<Func<DomainUnit, bool>>(predicate =>
                             {
                                 if (predicate(currentUnit))
                                 {
                                     return currentUnit;
                                 }

                                 return null;
                             }
                         );
        _mockUnitsService.Setup(x => x.GetChainString(currentUnit)).Returns("1 Platoon > CurrentUnit");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, unitString: AssignmentService.RemoveFlag);

        result.Should().NotBeNull();
        result.Message.Should().Contain("You have been removed from 1 Platoon > CurrentUnit");
        result.Icon.Should().Be(Icons.Promotion);
        _mockUnitsService.Verify(x => x.RemoveMember(MemberId, "CurrentUnit"), Times.Once);
        _mockAccountContext.Verify(
            x => x.Update(MemberId, It.IsAny<System.Linq.Expressions.Expression<Func<DomainAccount, string>>>(), (string)null),
            Times.Once
        );
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Unit_Remove_With_No_Current_Unit_Returns_Null()
    {
        var account = CreateAccount(unitAssignment: null);
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);

        var result = await _subject.UpdateUnitRankAndRole(MemberId, unitString: AssignmentService.RemoveFlag);

        result.Should().BeNull();
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Role_Assignment()
    {
        var account = CreateAccount();
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);

        var result = await _subject.UpdateUnitRankAndRole(MemberId, role: "Rifleman");

        result.Should().NotBeNull();
        result.Message.Should().Contain("You have been assigned as a Rifleman");
        result.Icon.Should().Be(Icons.Promotion);
        _mockAccountContext.Verify(
            x => x.Update(MemberId, It.IsAny<System.Linq.Expressions.Expression<Func<DomainAccount, string>>>(), "Rifleman"),
            Times.Once
        );
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Role_Assignment_After_Unit_Transfer()
    {
        var account = CreateAccount(unitAssignment: "OldUnit");
        SetupAccountContext(account);
        var newUnit = CreateUnit("NewUnit", UnitBranch.Combat, "newUnitId");
        SetupUnitLookup(newUnit);
        _mockUnitsService.Setup(x => x.GetChainString(newUnit)).Returns("NewUnit");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, unitString: "NewUnit", role: "Rifleman");

        result.Should().NotBeNull();
        result.Message.Should().Contain("You have been transferred to NewUnit as a Rifleman");
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Role_Remove_With_Existing_Role()
    {
        var account = CreateAccount(roleAssignment: "Medic");
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);

        var result = await _subject.UpdateUnitRankAndRole(MemberId, role: AssignmentService.RemoveFlag);

        result.Should().NotBeNull();
        result.Message.Should().Contain("You have been unassigned as a Medic");
        result.Icon.Should().Be(Icons.Promotion);
        _mockAccountContext.Verify(
            x => x.Update(MemberId, It.IsAny<System.Linq.Expressions.Expression<Func<DomainAccount, string>>>(), (string)null),
            Times.Once
        );
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Role_Remove_With_No_Current_Role()
    {
        var account = CreateAccount(roleAssignment: null);
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);

        var result = await _subject.UpdateUnitRankAndRole(MemberId, role: AssignmentService.RemoveFlag);

        result.Should().NotBeNull();
        result.Message.Should().Contain("You have been unassigned from your role");
        result.Icon.Should().Be(Icons.Promotion);
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Role_Remove_After_Unit_Transfer()
    {
        var account = CreateAccount(unitAssignment: "OldUnit", roleAssignment: "Medic");
        SetupAccountContext(account);
        var newUnit = CreateUnit("NewUnit", UnitBranch.Combat, "newUnitId");
        SetupUnitLookup(newUnit);
        _mockUnitsService.Setup(x => x.GetChainString(newUnit)).Returns("NewUnit");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, unitString: "NewUnit", role: AssignmentService.RemoveFlag);

        result.Should().NotBeNull();
        result.Message.Should().Contain("You have been transferred to NewUnit and unassigned as a Medic");
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Rank_Promotion()
    {
        var account = CreateAccount(rank: "Private");
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);
        _mockRanksService.Setup(x => x.IsSuperior("Corporal", "Private")).Returns(true);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(MemberId)).Returns("Cpl.J.Doe");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, rankString: "Corporal");

        result.Should().NotBeNull();
        result.Message.Should().Contain("You have been promoted to Corporal");
        result.Message.Should().Contain("Please change your TeamSpeak and Arma name to Cpl.J.Doe");
        result.Icon.Should().Be(Icons.Promotion);
    }
}
