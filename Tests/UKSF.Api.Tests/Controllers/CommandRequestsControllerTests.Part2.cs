using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public partial class CommandRequestsControllerTests
{
    [Fact]
    public async Task CreateRequestTransfer_Should_Create_Combat_Transfer_Request()
    {
        var request = CreateTransferRequest();
        var combatUnit = CreateUnit(_unitId, "Combat Unit", UnitBranch.Combat);
        var recipient = new DomainAccount { Id = _recipientId, UnitAssignment = "Current Unit" };

        _mockUnitsContext.Setup(x => x.GetSingle(request.Value)).Returns(combatUnit);
        _mockAccountContext.Setup(x => x.GetSingle(request.Recipient)).Returns(recipient);
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(false);

        await _subject.CreateRequestTransfer(request);

        _mockCommandRequestService.Verify(
            x => x.Add(
                It.Is<DomainCommandRequest>(r => r.Type == CommandRequestType.Transfer &&
                                                 r.DisplayValue == combatUnit.Name &&
                                                 r.DisplayFrom == recipient.UnitAssignment
                ),
                ChainOfCommandMode.Commander_And_Target_Commander
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateRequestTransfer_Should_Create_Auxiliary_Transfer_Request()
    {
        var request = CreateTransferRequest();
        var auxiliaryUnit = CreateUnit(_unitId, "Auxiliary Unit", UnitBranch.Auxiliary);

        _mockUnitsContext.Setup(x => x.GetSingle(request.Value)).Returns(auxiliaryUnit);
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(false);

        await _subject.CreateRequestTransfer(request);

        _mockCommandRequestService.Verify(
            x => x.Add(
                It.Is<DomainCommandRequest>(r => r.Type == CommandRequestType.AuxiliaryTransfer &&
                                                 r.DisplayValue == auxiliaryUnit.Name &&
                                                 r.DisplayFrom == "N/A"
                ),
                ChainOfCommandMode.Target_Commander
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateRequestTransfer_Should_Create_Secondary_Transfer_Request()
    {
        var request = CreateTransferRequest();
        var secondaryUnit = CreateUnit(_unitId, "Secondary Unit", UnitBranch.Secondary);

        _mockUnitsContext.Setup(x => x.GetSingle(request.Value)).Returns(secondaryUnit);
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(false);

        await _subject.CreateRequestTransfer(request);

        _mockCommandRequestService.Verify(
            x => x.Add(
                It.Is<DomainCommandRequest>(r => r.Type == CommandRequestType.SecondaryTransfer &&
                                                 r.DisplayValue == secondaryUnit.Name &&
                                                 r.DisplayFrom == "N/A"
                ),
                ChainOfCommandMode.Target_Commander
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateRequestTransfer_Should_Throw_When_Equivalent_Request_Exists()
    {
        var request = CreateTransferRequest();
        var combatUnit = CreateUnit(_unitId, "Combat Unit", UnitBranch.Combat);
        var recipient = new DomainAccount { Id = _recipientId, UnitAssignment = "Current Unit" };

        _mockUnitsContext.Setup(x => x.GetSingle(request.Value)).Returns(combatUnit);
        _mockAccountContext.Setup(x => x.GetSingle(request.Recipient)).Returns(recipient);
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(true);

        var exception = await Assert.ThrowsAsync<BadRequestException>(() => _subject.CreateRequestTransfer(request));
        exception.Message.Should().Be("An equivalent request already exists");
    }

    [Fact]
    public async Task CreateRequestUnitRemoval_Should_Create_Unit_Removal_Request()
    {
        var request = CreateUnitRemovalRequest();
        var auxiliaryUnit = CreateUnit(_unitId, "Auxiliary Unit", UnitBranch.Auxiliary);

        _mockUnitsContext.Setup(x => x.GetSingle(request.Value)).Returns(auxiliaryUnit);
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(false);

        await _subject.CreateRequestUnitRemoval(request);

        _mockCommandRequestService.Verify(
            x => x.Add(
                It.Is<DomainCommandRequest>(r => r.Type == CommandRequestType.UnitRemoval && r.DisplayValue == "N/A" && r.DisplayFrom == auxiliaryUnit.Name),
                ChainOfCommandMode.Target_Commander
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateRequestUnitRemoval_Should_Throw_When_Combat_Unit()
    {
        var request = CreateUnitRemovalRequest();
        var combatUnit = CreateUnit(_unitId, "Combat Unit", UnitBranch.Combat);

        _mockUnitsContext.Setup(x => x.GetSingle(request.Value)).Returns(combatUnit);

        var exception = await Assert.ThrowsAsync<BadRequestException>(() => _subject.CreateRequestUnitRemoval(request));
        exception.Message.Should().Be("To remove from a combat unit, use a Transfer request");
    }

    [Fact]
    public async Task CreateRequestChainOfCommandPosition_Should_Create_Unit_Role_Request()
    {
        var request = CreateUnitRoleRequest();
        var unit = new DomainUnit
        {
            Id = request.Value,
            Name = "Test Unit",
            ChainOfCommand = new ChainOfCommand(),
            Members = [request.Recipient]
        };

        _mockUnitsContext.Setup(x => x.GetSingle(request.Value)).Returns(unit);
        _mockChainOfCommandService.Setup(x => x.ChainOfCommandHasMember(It.IsAny<DomainUnit>(), request.Recipient)).Returns(true);
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(false);

        await _subject.CreateRequestChainOfCommandPosition(request);

        _mockCommandRequestService.Verify(
            x => x.Add(
                It.Is<DomainCommandRequest>(r => r.Type == CommandRequestType.ChainOfCommandPosition &&
                                                 r.Recipient == request.Recipient &&
                                                 r.Value == request.Value &&
                                                 r.SecondaryValue == request.SecondaryValue
                ),
                It.IsAny<ChainOfCommandMode>()
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateRequestChainOfCommandPosition_Should_Throw_When_No_Role_And_Removing()
    {
        var request = CreateUnitRoleRequest("None");
        var unit = new DomainUnit
        {
            Id = request.Value,
            Name = "Test Unit",
            ChainOfCommand = new ChainOfCommand(),
            Members = [request.Recipient]
        };

        _mockUnitsContext.Setup(x => x.GetSingle(request.Value)).Returns(unit);
        _mockChainOfCommandService.Setup(x => x.ChainOfCommandHasMember(It.IsAny<DomainUnit>(), request.Recipient)).Returns(false);

        var action = async () => await _subject.CreateRequestChainOfCommandPosition(request);
        var exception = await action.Should().ThrowAsync<BadRequestException>();
        exception.Which.Message.Should()
                 .Be(" has no chain of command position in Test Unit. If you are trying to remove them from the unit, use a Unit Removal request");
    }

    [Fact]
    public async Task CreateRequestChainOfCommandPosition_Should_Throw_When_Member_Not_In_Unit()
    {
        var request = CreateUnitRoleRequest();
        var unit = new DomainUnit
        {
            Id = request.Value,
            Name = "Test Unit",
            ChainOfCommand = new ChainOfCommand()
        };

        _mockUnitsContext.Setup(x => x.GetSingle(request.Value)).Returns(unit);

        var action = async () => await _subject.CreateRequestChainOfCommandPosition(request);
        var exception = await action.Should().ThrowAsync<BadRequestException>();
        exception.Which.Message.Should().Be(" is not a member of Test Unit. They must be a unit member before being assigned to a chain of command position");
    }

    [Fact]
    public async Task CreateRequestChainOfCommandPosition_Should_Throw_When_Assigning_To_Current_Position()
    {
        var request = CreateUnitRoleRequest();
        var unit = new DomainUnit
        {
            Id = request.Value,
            Name = "Test Unit",
            ChainOfCommand = new ChainOfCommand(),
            Members = [request.Recipient]
        };
        unit.ChainOfCommand.First = request.Recipient;

        _mockUnitsContext.Setup(x => x.GetSingle(request.Value)).Returns(unit);
        _mockChainOfCommandService.Setup(x => x.ChainOfCommandHasMember(It.IsAny<DomainUnit>(), request.Recipient)).Returns(true);
        _mockChainOfCommandService.Setup(x => x.MemberHasChainOfCommandPosition(request.Recipient, It.IsAny<DomainUnit>(), "1iC")).Returns(true);

        var action = async () => await _subject.CreateRequestChainOfCommandPosition(request);
        var exception = await action.Should().ThrowAsync<BadRequestException>();
        exception.Which.Message.Should().Be(" is already assigned to 1iC in Test Unit");
    }

    [Fact]
    public async Task CreateRequestChainOfCommandPosition_Should_Allow_Reassigning_To_Different_Position()
    {
        var request = CreateUnitRoleRequest();
        var unit = new DomainUnit
        {
            Id = request.Value,
            Name = "Test Unit",
            ChainOfCommand = new ChainOfCommand(),
            Members = [request.Recipient]
        };

        _mockUnitsContext.Setup(x => x.GetSingle(request.Value)).Returns(unit);
        _mockChainOfCommandService.Setup(x => x.ChainOfCommandHasMember(It.IsAny<DomainUnit>(), request.Recipient)).Returns(true);
        _mockChainOfCommandService.Setup(x => x.MemberHasChainOfCommandPosition(request.Recipient, It.IsAny<DomainUnit>(), request.SecondaryValue))
                                  .Returns(false);
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(false);

        await _subject.CreateRequestChainOfCommandPosition(request);

        _mockCommandRequestService.Verify(
            x => x.Add(
                It.Is<DomainCommandRequest>(r => r.Type == CommandRequestType.ChainOfCommandPosition &&
                                                 r.Recipient == request.Recipient &&
                                                 r.Value == request.Value &&
                                                 r.SecondaryValue == request.SecondaryValue
                ),
                It.IsAny<ChainOfCommandMode>()
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task CreateRequestRank_Should_Create_Promotion_Request()
    {
        var request = CreateRankRequest();
        var recipient = new DomainAccount { Id = _recipientId, Rank = "Private" };

        _mockAccountContext.Setup(x => x.GetSingle(request.Recipient)).Returns(recipient);
        _mockRanksService.Setup(x => x.IsSuperior(request.Value, recipient.Rank)).Returns(true);
        _mockCommandRequestService.Setup(x => x.DoesEquivalentRequestExist(It.IsAny<DomainCommandRequest>())).Returns(false);

        await _subject.CreateRequestRank(request);

        _mockCommandRequestService.Verify(
            x => x.Add(
                It.Is<DomainCommandRequest>(r => r.Type == CommandRequestType.Promotion && r.DisplayValue == request.Value && r.DisplayFrom == recipient.Rank),
                It.IsAny<ChainOfCommandMode>()
            ),
            Times.Once
        );
    }
}
