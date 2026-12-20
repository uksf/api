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
    private readonly Mock<IUnitsContext> _mockUnitsContext;
    private readonly Mock<IAccountService> _mockAccountService;
    private readonly ChainOfCommandService _chainOfCommandService;

    private readonly string _commanderId = ObjectId.GenerateNewId().ToString();
    private readonly string _recipientId = ObjectId.GenerateNewId().ToString();
    private readonly string _contextUserId = ObjectId.GenerateNewId().ToString();
    private readonly string _unitId = ObjectId.GenerateNewId().ToString();
    private readonly string _parentUnitId = ObjectId.GenerateNewId().ToString();
    private readonly string _rootUnitId = ObjectId.GenerateNewId().ToString();

    public ChainOfCommandServiceTests()
    {
        _mockUnitsContext = new Mock<IUnitsContext>();
        var mockHttpContextService = new Mock<IHttpContextService>();
        _mockAccountService = new Mock<IAccountService>();

        _chainOfCommandService = new ChainOfCommandService(_mockUnitsContext.Object, mockHttpContextService.Object, _mockAccountService.Object);

        mockHttpContextService.Setup(x => x.GetUserId()).Returns(_contextUserId);
    }

    private DomainUnit CreateUnit(string id, string name, bool hasCommander = false, string commanderId = null, string parent = "", string shortname = null)
    {
        var unit = new DomainUnit
        {
            Id = id,
            Name = name,
            Shortname = shortname ?? name,
            Parent = parent,
            Members = new List<string>(),
            ChainOfCommand = new ChainOfCommand(),
            Branch = UnitBranch.Combat
        };

        if (hasCommander)
        {
            var actualCommanderId = commanderId ?? _commanderId;
            unit.ChainOfCommand.First = actualCommanderId;
        }

        return unit;
    }

    [Theory]
    [InlineData(0, "1iC")]
    [InlineData(1, "2iC")]
    [InlineData(2, "3iC")]
    [InlineData(3, "NCOiC")]
    [InlineData(999, "")]
    public void GetChainOfCommandPositionName_Should_Return_Correct_Position_Name(int order, string expected)
    {
        var result = _chainOfCommandService.GetChainOfCommandPositionName(order);

        result.Should().Be(expected);
    }

    [Theory]
    [InlineData("1iC", 0)]
    [InlineData("2iC", 1)]
    [InlineData("3iC", 2)]
    [InlineData("NCOiC", 3)]
    [InlineData("NonExistent", 0)]
    public void GetChainOfCommandPositionOrder_Should_Return_Correct_Order(string positionName, int expected)
    {
        var result = _chainOfCommandService.GetChainOfCommandPositionOrder(positionName);

        result.Should().Be(expected);
    }

    [Fact]
    public void GetCommanderPositionName_Should_Return_1iC()
    {
        var result = _chainOfCommandService.GetCommanderPositionName();

        result.Should().Be("1iC");
    }

    [Fact]
    public void ResolveChain_Full_Mode_Should_Return_All_Commanders_Up_Chain()
    {
        var commanderId1 = ObjectId.GenerateNewId().ToString();
        var commanderId2 = ObjectId.GenerateNewId().ToString();
        var commanderId3 = ObjectId.GenerateNewId().ToString();

        var rootUnit = CreateUnit(_rootUnitId, "Root Unit", hasCommander: true, commanderId: commanderId3);
        var parentUnit = CreateUnit(_parentUnitId, "Parent Unit", hasCommander: true, parent: _rootUnitId, commanderId: commanderId2);
        var unit = CreateUnit(_unitId, "Test Unit", hasCommander: true, parent: _parentUnitId, commanderId: commanderId1);

        _mockUnitsContext.Setup(x => x.GetSingle(_unitId)).Returns(unit);
        _mockUnitsContext.Setup(x => x.GetSingle(_parentUnitId)).Returns(parentUnit);
        _mockUnitsContext.Setup(x => x.GetSingle(_rootUnitId)).Returns(rootUnit);

        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>()))
                         .Returns<Func<DomainUnit, bool>>(predicate => predicate(unit) ? unit :
                                                              predicate(parentUnit)    ? parentUnit :
                                                              predicate(rootUnit)      ? rootUnit : null
                         );

        var result = _chainOfCommandService.ResolveChain(ChainOfCommandMode.Full, _recipientId, unit, null);

        result.Should().HaveCount(3);
        result.Should().Contain(commanderId1);
        result.Should().Contain(commanderId2);
        result.Should().Contain(commanderId3);
    }

    [Fact]
    public void ResolveChain_Next_Commander_Mode_Should_Return_Next_Commander()
    {
        var unit = CreateUnit(_unitId, "Test Unit", hasCommander: true);

        var result = _chainOfCommandService.ResolveChain(ChainOfCommandMode.Next_Commander, _recipientId, unit, null);

        result.Should().HaveCount(1);
        result.Should().Contain(_commanderId);
    }

    [Fact]
    public void ResolveChain_Next_Commander_Exclude_Self_Should_Exclude_Context_User()
    {
        var unit = CreateUnit(_unitId, "Test Unit", hasCommander: true, commanderId: _contextUserId);

        var result = _chainOfCommandService.ResolveChain(ChainOfCommandMode.Next_Commander_Exclude_Self, _recipientId, unit, null);

        result.Should().BeEmpty();
    }

    [Fact]
    public void ResolveChain_Should_Exclude_Recipient_From_Chain()
    {
        var unit = CreateUnit(_unitId, "Test Unit", hasCommander: true, commanderId: _recipientId);

        var result = _chainOfCommandService.ResolveChain(ChainOfCommandMode.Next_Commander, _recipientId, unit, null);

        result.Should().BeEmpty();
    }

    [Fact]
    public void InContextChainOfCommand_Should_Return_True_For_Same_User()
    {
        var account = new DomainAccount { Id = _contextUserId, UnitAssignment = "Test Unit" };
        _mockAccountService.Setup(x => x.GetUserAccount()).Returns(account);

        var result = _chainOfCommandService.InContextChainOfCommand(_contextUserId);

        result.Should().BeTrue();
    }

    [Fact]
    public void InContextChainOfCommand_Should_Return_False_For_Non_Member()
    {
        var account = new DomainAccount { Id = _contextUserId, UnitAssignment = "Test Unit" };
        var unit = CreateUnit(_unitId, "Test Unit", hasCommander: false);

        _mockAccountService.Setup(x => x.GetUserAccount()).Returns(account);
        _mockUnitsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainUnit, bool>>())).Returns(unit);

        var result = _chainOfCommandService.InContextChainOfCommand(_recipientId);

        result.Should().BeFalse();
    }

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
}
