using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Services;

public partial class ChainOfCommandServiceTests
{
    [Fact]
    public void MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits_Should_Return_True_For_Combat_Unit()
    {
        var combatUnit = CreateUnit(_unitId, "Combat Unit", hasCommander: true, commanderId: _recipientId);
        combatUnit.Branch = UnitBranch.Combat;
        combatUnit.ChainOfCommand.First = _recipientId;

        var units = new List<DomainUnit> { combatUnit };
        _mockUnitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns<Func<DomainUnit, bool>>(predicate => units.Where(predicate));

        var result = _chainOfCommandService.MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits(_recipientId);

        result.Should().BeTrue();
    }

    [Fact]
    public void MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits_Should_Return_True_For_Auxiliary_Unit()
    {
        var auxiliaryUnit = CreateUnit(_unitId, "Auxiliary Unit", hasCommander: true, commanderId: _recipientId);
        auxiliaryUnit.Branch = UnitBranch.Auxiliary;
        auxiliaryUnit.ChainOfCommand.First = _recipientId;

        var units = new List<DomainUnit> { auxiliaryUnit };
        _mockUnitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns<Func<DomainUnit, bool>>(predicate => units.Where(predicate));

        var result = _chainOfCommandService.MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits(_recipientId);

        result.Should().BeTrue();
    }

    [Fact]
    public void MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits_Should_Return_False_For_Secondary_Unit()
    {
        var secondaryUnit = CreateUnit(_unitId, "Secondary Unit", hasCommander: true, commanderId: _recipientId);
        secondaryUnit.Branch = UnitBranch.Secondary;
        secondaryUnit.ChainOfCommand.First = _recipientId;

        var units = new List<DomainUnit> { secondaryUnit };
        _mockUnitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns<Func<DomainUnit, bool>>(predicate => units.Where(predicate));

        var result = _chainOfCommandService.MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits(_recipientId);

        result.Should().BeFalse();
    }

    [Fact]
    public void MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits_Should_Return_True_When_Member_In_Both_Combat_And_Secondary()
    {
        var combatUnit = CreateUnit("combat-unit-id", "Combat Unit", hasCommander: true, commanderId: _recipientId);
        combatUnit.Branch = UnitBranch.Combat;
        combatUnit.ChainOfCommand.First = _recipientId;

        var secondaryUnit = CreateUnit("secondary-unit-id", "Secondary Unit", hasCommander: true, commanderId: _recipientId);
        secondaryUnit.Branch = UnitBranch.Secondary;
        secondaryUnit.ChainOfCommand.First = _recipientId;

        var units = new List<DomainUnit> { combatUnit, secondaryUnit };
        _mockUnitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns<Func<DomainUnit, bool>>(predicate => units.Where(predicate));

        var result = _chainOfCommandService.MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits(_recipientId);

        result.Should().BeTrue();
    }

    [Fact]
    public void MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits_Should_Return_False_When_No_Units()
    {
        _mockUnitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>()))
                         .Returns<Func<DomainUnit, bool>>(predicate => new List<DomainUnit>().Where(predicate));

        var result = _chainOfCommandService.MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits(_recipientId);

        result.Should().BeFalse();
    }

    [Fact]
    public void MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits_Should_Return_False_When_Member_Has_No_Chain_Of_Command_Position()
    {
        var combatUnit = CreateUnit(_unitId, "Combat Unit", hasCommander: false);
        combatUnit.Branch = UnitBranch.Combat;

        var units = new List<DomainUnit> { combatUnit };
        _mockUnitsContext.Setup(x => x.Get(It.IsAny<Func<DomainUnit, bool>>())).Returns<Func<DomainUnit, bool>>(predicate => units.Where(predicate));

        var result = _chainOfCommandService.MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits(_recipientId);

        result.Should().BeFalse();
    }

    [Fact]
    public async Task SetMemberChainOfCommandPosition_Remove_ShouldNotMutateCachedUnit()
    {
        var memberId = ObjectId.GenerateNewId().ToString();
        var unit = CreateUnit(_unitId, "Test Unit", hasCommander: true, commanderId: memberId);
        unit.ChainOfCommand.Second = ObjectId.GenerateNewId().ToString();

        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(unit);

        await _chainOfCommandService.SetMemberChainOfCommandPosition(memberId, unit);

        unit.ChainOfCommand.First.Should().Be(memberId, "the cached unit's ChainOfCommand should not be mutated");
    }

    [Fact]
    public async Task SetMemberChainOfCommandPosition_SetNew_ShouldNotMutateCachedUnit()
    {
        var memberId = ObjectId.GenerateNewId().ToString();
        var existingCommander = ObjectId.GenerateNewId().ToString();
        var unit = CreateUnit(_unitId, "Test Unit", hasCommander: true, commanderId: existingCommander);

        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(unit);

        await _chainOfCommandService.SetMemberChainOfCommandPosition(memberId, unit, "2iC");

        unit.ChainOfCommand.Second.Should().BeNull("the cached unit's ChainOfCommand should not be mutated");
    }

    [Fact]
    public void HasChainOfCommandPosition_By_UnitId_Should_Return_True_When_Position_Is_Filled()
    {
        var unit = CreateUnit(_unitId, "Test Unit", hasCommander: true);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(unit);

        var result = _chainOfCommandService.HasChainOfCommandPosition(_unitId, "1iC");

        result.Should().BeTrue();
    }

    [Fact]
    public void HasChainOfCommandPosition_By_UnitId_Should_Return_False_When_Position_Is_Empty()
    {
        var unit = CreateUnit(_unitId, "Test Unit", hasCommander: false);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(unit);

        var result = _chainOfCommandService.HasChainOfCommandPosition(_unitId, "1iC");

        result.Should().BeFalse();
    }

    [Fact]
    public void GetMemberChainOfCommandOrder_Should_Return_Correct_Order_For_1iC()
    {
        var account = new DomainAccount { Id = _commanderId };
        var unit = CreateUnit(_unitId, "Test Unit", hasCommander: true, commanderId: _commanderId);

        var result = _chainOfCommandService.GetMemberChainOfCommandOrder(account, unit);

        result.Should().Be(int.MaxValue);
    }

    [Fact]
    public void GetMemberChainOfCommandOrder_Should_Return_Negative_One_When_Member_Has_No_Position()
    {
        var nonMemberId = ObjectId.GenerateNewId().ToString();
        var account = new DomainAccount { Id = nonMemberId };
        var unit = CreateUnit(_unitId, "Test Unit", hasCommander: true, commanderId: _commanderId);

        var result = _chainOfCommandService.GetMemberChainOfCommandOrder(account, unit);

        result.Should().Be(-1);
    }

    [Fact]
    public void GetChainOfCommandPosition_Should_Return_Correct_Position_Name()
    {
        var unit = CreateUnit(_unitId, "Test Unit", hasCommander: true, commanderId: _commanderId);

        var result = _chainOfCommandService.GetChainOfCommandPosition(unit, _commanderId);

        result.Should().Be("1iC");
    }

    [Fact]
    public void GetChainOfCommandPosition_Should_Return_Empty_When_Member_Has_No_Position()
    {
        var nonMemberId = ObjectId.GenerateNewId().ToString();
        var unit = CreateUnit(_unitId, "Test Unit", hasCommander: true, commanderId: _commanderId);

        var result = _chainOfCommandService.GetChainOfCommandPosition(unit, nonMemberId);

        result.Should().BeEmpty();
    }
}
