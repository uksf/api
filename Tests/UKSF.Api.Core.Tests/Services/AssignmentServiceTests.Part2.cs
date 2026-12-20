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
    [Fact]
    public async Task UpdateUnitRankAndRole_Rank_Promotion_From_Null()
    {
        var account = CreateAccount(rank: null);
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(MemberId)).Returns("Pvt.J.Doe");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, rankString: "Private");

        result.Should().NotBeNull();
        result.Message.Should().Contain("You have been promoted to Private");
        result.Icon.Should().Be(Icons.Promotion);
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Rank_Demotion()
    {
        var account = CreateAccount(rank: "Corporal");
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);
        _mockRanksService.Setup(x => x.IsSuperior("Private", "Corporal")).Returns(false);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(MemberId)).Returns("Pvt.J.Doe");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, rankString: "Private");

        result.Should().NotBeNull();
        result.Message.Should().Contain("You have been demoted to Private");
        result.Icon.Should().Be(Icons.Promotion);
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Rank_Same_As_Current_Returns_Null()
    {
        var account = CreateAccount(rank: "Private");
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);

        var result = await _subject.UpdateUnitRankAndRole(MemberId, rankString: "Private");

        result.Should().BeNull();
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Rank_Remove()
    {
        var account = CreateAccount(rank: "Corporal");
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(MemberId)).Returns("J.Doe");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, rankString: AssignmentService.RemoveFlag);

        result.Should().NotBeNull();
        result.Message.Should().Contain("You have been demoted from Corporal");
        result.Icon.Should().Be(Icons.Promotion);
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Combined_Unit_Role_Rank()
    {
        var account = CreateAccount(rank: "Private", unitAssignment: "OldUnit");
        SetupAccountContext(account);
        var newUnit = CreateUnit("NewUnit", UnitBranch.Combat, "newUnitId");
        SetupUnitLookup(newUnit);
        _mockUnitsService.Setup(x => x.GetChainString(newUnit)).Returns("NewUnit");
        _mockRanksService.Setup(x => x.IsSuperior("Corporal", "Private")).Returns(true);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(MemberId)).Returns("Cpl.J.Doe");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, unitString: "NewUnit", role: "Rifleman", rankString: "Corporal");

        result.Should().NotBeNull();
        result.Message.Should().Contain("You have been transferred to NewUnit");
        result.Message.Should().Contain("as a Rifleman");
        result.Message.Should().Contain("and promoted to Corporal");
        result.Icon.Should().Be(Icons.Promotion);
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Custom_Message_Overrides_Generated()
    {
        var account = CreateAccount();
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);

        var result = await _subject.UpdateUnitRankAndRole(MemberId, role: "Rifleman", message: "Custom message here");

        result.Should().NotBeNull();
        result.Message.Should().Be("Custom message here");
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Reason_Appended()
    {
        var account = CreateAccount();
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);

        var result = await _subject.UpdateUnitRankAndRole(MemberId, role: "Rifleman", reason: "outstanding performance");

        result.Should().NotBeNull();
        result.Message.Should().Contain("because outstanding performance");
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Rank_Update_Appends_Name_Change_Reminder()
    {
        var account = CreateAccount(rank: "Private");
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);
        _mockRanksService.Setup(x => x.IsSuperior("Corporal", "Private")).Returns(true);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(MemberId)).Returns("Cpl.J.Doe");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, rankString: "Corporal");

        result.Should().NotBeNull();
        result.Message.Should().Contain("Please change your TeamSpeak and Arma name to Cpl.J.Doe");
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Service_Record_Created()
    {
        var account = CreateAccount();
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);

        await _subject.UpdateUnitRankAndRole(MemberId, role: "Rifleman", notes: "Test notes");

        _mockServiceRecordService.Verify(x => x.AddServiceRecord(MemberId, It.IsAny<string>(), "Test notes"), Times.Once);
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Calls_UpdateGroupsAndRoles()
    {
        var account = CreateAccount();
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);

        await _subject.UpdateUnitRankAndRole(MemberId, role: "Rifleman");

        _mockEventBus.Verify(x => x.Send(It.IsAny<ContextEventData<DomainAccount>>(), nameof(AssignmentService)), Times.Once);
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Message_Is_RemoveFlag_Returns_Null()
    {
        var account = CreateAccount();
        SetupAccountContext(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns((DomainUnit)null);

        var result = await _subject.UpdateUnitRankAndRole(MemberId, role: "Rifleman", message: AssignmentService.RemoveFlag);

        result.Should().BeNull();
        _mockServiceRecordService.Verify(x => x.AddServiceRecord(MemberId, AssignmentService.RemoveFlag, ""), Times.Once);
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Demotion_With_Positive_Unit_Transfer_Is_Positive()
    {
        var account = CreateAccount(rank: "Corporal", unitAssignment: "OldUnit");
        SetupAccountContext(account);
        var newUnit = CreateUnit("NewUnit", UnitBranch.Combat, "newUnitId");
        SetupUnitLookup(newUnit);
        _mockUnitsService.Setup(x => x.GetChainString(newUnit)).Returns("NewUnit");
        _mockRanksService.Setup(x => x.IsSuperior("Private", "Corporal")).Returns(false);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(MemberId)).Returns("Pvt.J.Doe");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, unitString: "NewUnit", rankString: "Private");

        result.Should().NotBeNull();
        result.Icon.Should().Be(Icons.Promotion);
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Rank_Promotion_Overrides_Negative_Unit()
    {
        var account = CreateAccount(rank: "Private", unitAssignment: "CurrentUnit");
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
        _mockUnitsService.Setup(x => x.GetChainString(currentUnit)).Returns("CurrentUnit");
        _mockRanksService.Setup(x => x.IsSuperior("Corporal", "Private")).Returns(true);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(MemberId)).Returns("Cpl.J.Doe");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, unitString: AssignmentService.RemoveFlag, rankString: "Corporal");

        result.Should().NotBeNull();
        result.Icon.Should().Be(Icons.Promotion);
    }

    [Fact]
    public async Task UpdateUnitRankAndRole_Role_Remove_After_Unit_Transfer_Uses_And_Prefix()
    {
        var account = CreateAccount(unitAssignment: "OldUnit", roleAssignment: null);
        SetupAccountContext(account);
        var newUnit = CreateUnit("NewUnit", UnitBranch.Combat, "newUnitId");
        SetupUnitLookup(newUnit);
        _mockUnitsService.Setup(x => x.GetChainString(newUnit)).Returns("NewUnit");

        var result = await _subject.UpdateUnitRankAndRole(MemberId, unitString: "NewUnit", role: AssignmentService.RemoveFlag);

        result.Should().NotBeNull();
        result.Message.Should().Contain("and unassigned from your role");
    }

    [Fact]
    public async Task AssignUnitChainOfCommandPosition_Calls_SetMemberChainOfCommandPosition_And_UpdateGroupsAndRoles()
    {
        var account = CreateAccount();
        SetupAccountContext(account);

        await _subject.AssignUnitChainOfCommandPosition(MemberId, "unit1", "1iC");

        _mockChainOfCommandService.Verify(x => x.SetMemberChainOfCommandPosition(MemberId, "unit1", "1iC"), Times.Once);
        _mockEventBus.Verify(x => x.Send(It.IsAny<ContextEventData<DomainAccount>>(), nameof(AssignmentService)), Times.Once);
    }

    [Fact]
    public async Task UnassignAllUnits_Removes_From_All_Units_And_Calls_UpdateGroupsAndRoles()
    {
        var account = CreateAccount();
        SetupAccountContext(account);
        var unit1 = CreateUnit("Unit1", id: "u1");
        var unit2 = CreateUnit("Unit2", id: "u2");
        var unit3 = CreateUnit("Unit3", id: "u3");
        _mockUnitsContext.Setup(x => x.Get())
        .Returns(
            new List<DomainUnit>
            {
                unit1,
                unit2,
                unit3
            }
        );

        await _subject.UnassignAllUnits(MemberId);

        _mockUnitsService.Verify(x => x.RemoveMember(MemberId, unit1), Times.Once);
        _mockUnitsService.Verify(x => x.RemoveMember(MemberId, unit2), Times.Once);
        _mockUnitsService.Verify(x => x.RemoveMember(MemberId, unit3), Times.Once);
        _mockEventBus.Verify(x => x.Send(It.IsAny<ContextEventData<DomainAccount>>(), nameof(AssignmentService)), Times.Once);
    }
}
