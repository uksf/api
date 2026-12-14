using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Tests.Services;

public partial class CommandRequestCompletionServiceTests
{
    [Fact]
    public async Task Resolve_WhenDischarge_AndApproved_ExistingDischargeCollection_ShouldUpdateExistingAndSetReinstatedFalse()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Discharge, recipient: "account-1", reason: "Inactive", displayRequester: "Admin User");
        SetupApproved(id, request);
        var account = new DomainAccount
        {
            Id = "account-1",
            Rank = "Corporal",
            UnitAssignment = "2 Section",
            RoleAssignment = "Team Leader",
            Firstname = "Jane",
            Lastname = "Doe"
        };
        _mockAccountContext.Setup(x => x.GetSingle("account-1")).Returns(account);
        var existingCollection = new DomainDischargeCollection
        {
            Id = "dc-1",
            AccountId = "account-1",
            Name = "Doe.J",
            Reinstated = true,
            Discharges = new List<DomainDischarge> { new() { Rank = "Private", Reason = "Previous discharge" } }
        };
        _mockDischargeContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainDischargeCollection, bool>>())).Returns(existingCollection);
        var notification = new DomainNotification();
        _mockAssignmentService.Setup(x => x.UpdateUnitRankAndRole(
                                         "account-1",
                                         AssignmentService.RemoveFlag,
                                         AssignmentService.RemoveFlag,
                                         AssignmentService.RemoveFlag,
                                         "Inactive",
                                         "",
                                         AssignmentService.RemoveFlag
                                     )
                              )
                              .ReturnsAsync(notification);

        await _subject.Resolve(id);

        _mockDischargeContext.Verify(x => x.Update("dc-1", It.IsAny<UpdateDefinition<DomainDischargeCollection>>()), Times.Once);
        _mockDischargeContext.Verify(x => x.Add(It.IsAny<DomainDischargeCollection>()), Times.Never);
        existingCollection.Discharges.Should().HaveCount(2);
        existingCollection.Discharges[1].Rank.Should().Be("Corporal");
    }

    [Fact]
    public async Task Resolve_WhenDischarge_AndRejected_ShouldOnlyArchive()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Discharge);
        SetupRejected(id, request);

        await _subject.Resolve(id);

        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
        _mockDischargeContext.Verify(x => x.Add(It.IsAny<DomainDischargeCollection>()), Times.Never);
        _mockAssignmentService.Verify(
            x => x.UpdateUnitRankAndRole(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()
            ),
            Times.Never
        );
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("rejected"))), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenRole_AndApproved_WithNone_ShouldPassRemoveFlag()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Role, recipient: "account-1", value: "None", reason: "No longer needed");
        SetupApproved(id, request);
        var notification = new DomainNotification();
        _mockAssignmentService.Setup(x => x.UpdateUnitRankAndRole("account-1", "", AssignmentService.RemoveFlag, "", "", "", "No longer needed"))
                              .ReturnsAsync(notification);

        await _subject.Resolve(id);

        _mockAssignmentService.Verify(x => x.UpdateUnitRankAndRole("account-1", "", AssignmentService.RemoveFlag, "", "", "", "No longer needed"), Times.Once);
        _mockNotificationsService.Verify(x => x.Add(notification), Times.Once);
        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenRole_AndApproved_WithActualRole_ShouldPassRoleValue()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Role, recipient: "account-1", value: "Medic", reason: "Qualified");
        SetupApproved(id, request);
        var notification = new DomainNotification();
        _mockAssignmentService.Setup(x => x.UpdateUnitRankAndRole("account-1", "", "Medic", "", "", "", "Qualified")).ReturnsAsync(notification);

        await _subject.Resolve(id);

        _mockAssignmentService.Verify(x => x.UpdateUnitRankAndRole("account-1", "", "Medic", "", "", "", "Qualified"), Times.Once);
        _mockNotificationsService.Verify(x => x.Add(notification), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenRole_AndRejected_ShouldOnlyArchive()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Role);
        SetupRejected(id, request);

        await _subject.Resolve(id);

        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
        _mockAssignmentService.Verify(
            x => x.UpdateUnitRankAndRole(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()
            ),
            Times.Never
        );
    }

    [Fact]
    public async Task Resolve_WhenChainOfCommandPosition_AndApproved_SecondaryValueNone_EmptyValue_ShouldUnassignAll()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.ChainOfCommandPosition, recipient: "account-1", value: "", secondaryValue: "None");
        SetupApproved(id, request);

        await _subject.Resolve(id);

        _mockAssignmentService.Verify(x => x.UnassignAllUnitChainOfCommandPositions("account-1"), Times.Once);
        _mockNotificationsService.Verify(
            x => x.Add(
                It.Is<DomainNotification>(n => n.Owner == "account-1" &&
                                               n.Message == "You have been unassigned from all chain of command positions in all units" &&
                                               n.Icon == Icons.Demotion
                )
            ),
            Times.Once
        );
        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenChainOfCommandPosition_AndApproved_SecondaryValueNone_WithValue_ShouldUnassignFromUnit()
    {
        var id = "request-1";
        var unitId = "unit-1";
        var request = CreateRequest(id, CommandRequestType.ChainOfCommandPosition, recipient: "account-1", value: unitId, secondaryValue: "None");
        SetupApproved(id, request);
        var unit = new DomainUnit { Id = unitId, Name = "1 Platoon" };
        _mockUnitsContext.Setup(x => x.GetSingle(unitId)).Returns(unit);
        _mockAssignmentService.Setup(x => x.UnassignUnitChainOfCommandPosition("account-1", unitId)).ReturnsAsync("Commander");
        _mockUnitsService.Setup(x => x.GetChainString(unit)).Returns("1 Platoon");

        await _subject.Resolve(id);

        _mockAssignmentService.Verify(x => x.UnassignUnitChainOfCommandPosition("account-1", unitId), Times.Once);
        _mockNotificationsService.Verify(
            x => x.Add(
                It.Is<DomainNotification>(n => n.Owner == "account-1" &&
                                               n.Message.Contains("unassigned as") &&
                                               n.Message.Contains("Commander") &&
                                               n.Message.Contains("1 Platoon") &&
                                               n.Icon == Icons.Demotion
                )
            ),
            Times.Once
        );
    }

    [Fact]
    public async Task Resolve_WhenChainOfCommandPosition_AndApproved_WithSecondaryValue_ShouldAssignPosition()
    {
        var id = "request-1";
        var unitId = "unit-1";
        var request = CreateRequest(id, CommandRequestType.ChainOfCommandPosition, recipient: "account-1", value: unitId, secondaryValue: "Commander");
        SetupApproved(id, request);
        var unit = new DomainUnit { Id = unitId, Name = "1 Platoon" };
        _mockUnitsContext.Setup(x => x.GetSingle(unitId)).Returns(unit);
        _mockUnitsService.Setup(x => x.GetChainString(unit)).Returns("1 Platoon");

        await _subject.Resolve(id);

        _mockAssignmentService.Verify(x => x.AssignUnitChainOfCommandPosition("account-1", unitId, "Commander"), Times.Once);
        _mockNotificationsService.Verify(
            x => x.Add(
                It.Is<DomainNotification>(n => n.Owner == "account-1" &&
                                               n.Message.Contains("assigned as") &&
                                               n.Message.Contains("Commander") &&
                                               n.Message.Contains("1 Platoon") &&
                                               n.Icon == Icons.Promotion
                )
            ),
            Times.Once
        );
        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenChainOfCommandPosition_AndRejected_ShouldOnlyArchive()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.ChainOfCommandPosition, value: "unit-1");
        SetupRejected(id, request);

        await _subject.Resolve(id);

        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
        _mockAssignmentService.Verify(x => x.AssignUnitChainOfCommandPosition(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _mockAssignmentService.Verify(x => x.UnassignUnitChainOfCommandPosition(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _mockAssignmentService.Verify(x => x.UnassignAllUnitChainOfCommandPositions(It.IsAny<string>()), Times.Never);
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("rejected"))), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenTransfer_AndApproved_ShouldLookUpUnitAndUpdateRankAndRole()
    {
        var id = "request-1";
        var unitId = "unit-1";
        var request = CreateRequest(id, CommandRequestType.Transfer, recipient: "account-1", value: unitId, reason: "Reassignment");
        SetupApproved(id, request);
        var unit = new DomainUnit { Id = unitId, Name = "2 Platoon" };
        _mockUnitsContext.Setup(x => x.GetSingle(unitId)).Returns(unit);
        var notification = new DomainNotification();
        _mockAssignmentService.Setup(x => x.UpdateUnitRankAndRole("account-1", "2 Platoon", "", "", "", "", "Reassignment")).ReturnsAsync(notification);

        await _subject.Resolve(id);

        _mockAssignmentService.Verify(x => x.UpdateUnitRankAndRole("account-1", "2 Platoon", "", "", "", "", "Reassignment"), Times.Once);
        _mockNotificationsService.Verify(x => x.Add(notification), Times.Once);
        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("approved"))), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenAuxiliaryTransfer_AndApproved_ShouldLookUpUnitAndUpdate()
    {
        var id = "request-1";
        var unitId = "unit-1";
        var request = CreateRequest(id, CommandRequestType.AuxiliaryTransfer, recipient: "account-1", value: unitId, reason: "Aux transfer");
        SetupApproved(id, request);
        var unit = new DomainUnit { Id = unitId, Name = "Support" };
        _mockUnitsContext.Setup(x => x.GetSingle(unitId)).Returns(unit);
        var notification = new DomainNotification();
        _mockAssignmentService.Setup(x => x.UpdateUnitRankAndRole("account-1", "Support", "", "", "", "", "Aux transfer")).ReturnsAsync(notification);

        await _subject.Resolve(id);

        _mockAssignmentService.Verify(x => x.UpdateUnitRankAndRole("account-1", "Support", "", "", "", "", "Aux transfer"), Times.Once);
    }
}
