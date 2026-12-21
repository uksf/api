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
    public async Task UnassignAllUnitChainOfCommandPositions_Clears_All_Units_And_Calls_UpdateGroupsAndRoles()
    {
        var account = CreateAccount();
        SetupAccountContext(account);
        var unit1 = CreateUnit("Unit1", id: "u1");
        var unit2 = CreateUnit("Unit2", id: "u2");
        _mockUnitsContext.Setup(x => x.Get()).Returns(new List<DomainUnit> { unit1, unit2 });

        await _subject.UnassignAllUnitChainOfCommandPositions(MemberId);

        _mockChainOfCommandService.Verify(x => x.SetMemberChainOfCommandPosition(MemberId, unit1, ""), Times.Once);
        _mockChainOfCommandService.Verify(x => x.SetMemberChainOfCommandPosition(MemberId, unit2, ""), Times.Once);
        _mockEventBus.Verify(x => x.Send(It.IsAny<ContextEventData<DomainAccount>>(), nameof(AssignmentService)), Times.Once);
    }

    [Fact]
    public async Task UnassignUnitChainOfCommandPosition_Member_Has_Position_Returns_Position_Name()
    {
        var account = CreateAccount();
        SetupAccountContext(account);
        var unit = CreateUnit("TestUnit", id: "unitId");
        unit.ChainOfCommand = new ChainOfCommand { First = MemberId };
        _mockUnitsContext.Setup(x => x.GetSingle("unitId")).Returns(unit);
        _mockChainOfCommandService.Setup(x => x.ChainOfCommandHasMember(unit, MemberId)).Returns(true);

        var result = await _subject.UnassignUnitChainOfCommandPosition(MemberId, "unitId");

        result.Should().Be("1iC");
        _mockChainOfCommandService.Verify(x => x.SetMemberChainOfCommandPosition(MemberId, "unitId", ""), Times.Once);
        _mockEventBus.Verify(x => x.Send(It.IsAny<ContextEventData<DomainAccount>>(), nameof(AssignmentService)), Times.Once);
    }

    [Fact]
    public async Task UnassignUnitChainOfCommandPosition_Member_Not_In_Chain_Returns_Empty()
    {
        var unit = CreateUnit("TestUnit", id: "unitId");
        unit.ChainOfCommand = new ChainOfCommand();
        _mockUnitsContext.Setup(x => x.GetSingle("unitId")).Returns(unit);
        _mockChainOfCommandService.Setup(x => x.ChainOfCommandHasMember(unit, MemberId)).Returns(false);

        var result = await _subject.UnassignUnitChainOfCommandPosition(MemberId, "unitId");

        result.Should().BeEmpty();
        _mockChainOfCommandService.Verify(x => x.SetMemberChainOfCommandPosition(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _mockEventBus.Verify(x => x.Send(It.IsAny<EventData>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task UnassignUnit_Gets_Unit_And_Removes_Member()
    {
        var account = CreateAccount();
        SetupAccountContext(account);
        var unit = CreateUnit("TestUnit", id: "unitId");
        _mockUnitsContext.Setup(x => x.GetSingle("unitId")).Returns(unit);

        await _subject.UnassignUnit(MemberId, "unitId");

        _mockUnitsService.Verify(x => x.RemoveMember(MemberId, unit), Times.Once);
        _mockEventBus.Verify(x => x.Send(It.IsAny<ContextEventData<DomainAccount>>(), nameof(AssignmentService)), Times.Once);
    }

    [Fact]
    public void UpdateGroupsAndRoles_Sends_ContextEventData_To_EventBus()
    {
        var account = CreateAccount();
        SetupAccountContext(account);

        _subject.UpdateGroupsAndRoles(MemberId);

        _mockEventBus.Verify(
            x => x.Send(It.Is<ContextEventData<DomainAccount>>(e => e.Id == MemberId && e.Data == account), nameof(AssignmentService)),
            Times.Once
        );
    }
}
