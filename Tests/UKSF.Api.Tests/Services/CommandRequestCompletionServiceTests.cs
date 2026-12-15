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
    private readonly Mock<IDischargeContext> _mockDischargeContext = new();
    private readonly Mock<ICommandRequestContext> _mockCommandRequestContext = new();
    private readonly Mock<IAccountContext> _mockAccountContext = new();
    private readonly Mock<IUnitsContext> _mockUnitsContext = new();
    private readonly Mock<IHttpContextService> _mockHttpContextService = new();
    private readonly Mock<ICommandRequestService> _mockCommandRequestService = new();
    private readonly Mock<IAssignmentService> _mockAssignmentService = new();
    private readonly Mock<ILoaService> _mockLoaService = new();
    private readonly Mock<IUnitsService> _mockUnitsService = new();
    private readonly Mock<IHubContext<CommandRequestsHub, ICommandRequestsClient>> _mockHub = new();
    private readonly Mock<ICommandRequestsClient> _mockHubClients = new();
    private readonly Mock<INotificationsService> _mockNotificationsService = new();
    private readonly Mock<IDisplayNameService> _mockDisplayNameService = new();
    private readonly Mock<IUksfLogger> _mockLogger = new();
    private readonly Mock<IMedicAttachmentService> _mockMedicAttachmentService = new();
    private readonly CommandRequestCompletionService _subject;

    public CommandRequestCompletionServiceTests()
    {
        _mockHubClients.Setup(x => x.ReceiveRequestUpdate()).Returns(Task.CompletedTask);
        _mockHub.Setup(x => x.Clients.All).Returns(_mockHubClients.Object);
        _mockHttpContextService.Setup(x => x.GetUserId()).Returns("actor-default");
        _mockCommandRequestContext.Setup(x => x.FindAndUpdate(
                                             It.IsAny<Expression<Func<DomainCommandRequest, bool>>>(),
                                             It.IsAny<UpdateDefinition<DomainCommandRequest>>()
                                         )
                                  )
                                  .ReturnsAsync(true);
        _mockDisplayNameService.Setup(x => x.GetDisplayName(It.IsAny<string>())).Returns<string>(id => $"Name({id})");

        _subject = new CommandRequestCompletionService(
            _mockDischargeContext.Object,
            _mockCommandRequestContext.Object,
            _mockAccountContext.Object,
            _mockUnitsContext.Object,
            _mockCommandRequestService.Object,
            _mockAssignmentService.Object,
            _mockLoaService.Object,
            _mockUnitsService.Object,
            _mockHub.Object,
            _mockNotificationsService.Object,
            _mockHttpContextService.Object,
            _mockDisplayNameService.Object,
            _mockLogger.Object,
            _mockMedicAttachmentService.Object
        );
    }

    [Fact]
    public async Task Resolve_ShouldOnlySendSignalRUpdate_WhenNeitherApprovedNorRejected()
    {
        var id = "request-1";
        _mockCommandRequestService.Setup(x => x.IsRequestApproved(id)).Returns(false);
        _mockCommandRequestService.Setup(x => x.IsRequestRejected(id)).Returns(false);

        await _subject.Resolve(id);

        _mockHubClients.Verify(x => x.ReceiveRequestUpdate(), Times.Once);
        _mockCommandRequestContext.Verify(x => x.GetSingle(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Resolve_ShouldThrowBadRequestException_WhenTypeUnrecognized()
    {
        var id = "request-1";
        var request = CreateRequest(id, "UnknownType");
        SetupApproved(id, request);

        var act = () => _subject.Resolve(id);

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("Request type not recognized: 'UnknownType'");
        _mockHubClients.Verify(x => x.ReceiveRequestUpdate(), Times.Never);
    }

    [Fact]
    public async Task Resolve_WhenPromotion_AndApproved_ShouldUpdateRankAndNotifyAndArchiveAndLog()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Promotion, recipient: "account-1", value: "Corporal", reason: "Good work");
        SetupApproved(id, request);
        SetupAccountForRank("account-1", "Private", "Rifleman");
        var notification = new DomainNotification();
        _mockAssignmentService.Setup(x => x.UpdateUnitRankAndRole("account-1", "", "Rifleman", "Corporal", "", "", "Good work")).ReturnsAsync(notification);

        await _subject.Resolve(id);

        _mockAssignmentService.Verify(x => x.UpdateUnitRankAndRole("account-1", "", "Rifleman", "Corporal", "", "", "Good work"), Times.Once);
        _mockNotificationsService.Verify(x => x.Add(notification), Times.Once);
        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("approved"))), Times.Once);
        _mockHubClients.Verify(x => x.ReceiveRequestUpdate(), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenPromotion_AndApproved_RecruitToPrivate_ShouldPassRiflemanAsRole()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Promotion, recipient: "account-1", value: "Private");
        SetupApproved(id, request);
        SetupAccountForRank("account-1", "Recruit", "");
        var notification = new DomainNotification();
        _mockAssignmentService.Setup(x => x.UpdateUnitRankAndRole("account-1", "", "Rifleman", "Private", "", "", "")).ReturnsAsync(notification);

        await _subject.Resolve(id);

        _mockAssignmentService.Verify(x => x.UpdateUnitRankAndRole("account-1", "", "Rifleman", "Private", "", "", ""), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenPromotion_AndApproved_NonRecruit_ShouldPassExistingRoleAssignment()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Promotion, recipient: "account-1", value: "Sergeant");
        SetupApproved(id, request);
        SetupAccountForRank("account-1", "Corporal", "Team Leader");
        var notification = new DomainNotification();
        _mockAssignmentService.Setup(x => x.UpdateUnitRankAndRole("account-1", "", "Team Leader", "Sergeant", "", "", "")).ReturnsAsync(notification);

        await _subject.Resolve(id);

        _mockAssignmentService.Verify(x => x.UpdateUnitRankAndRole("account-1", "", "Team Leader", "Sergeant", "", "", ""), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenDemotion_AndApproved_ShouldUpdateRankAndArchive()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Demotion, recipient: "account-1", value: "Private");
        SetupApproved(id, request);
        SetupAccountForRank("account-1", "Corporal", "Team Leader");
        var notification = new DomainNotification();
        _mockAssignmentService.Setup(x => x.UpdateUnitRankAndRole("account-1", "", "Team Leader", "Private", "", "", "")).ReturnsAsync(notification);

        await _subject.Resolve(id);

        _mockAssignmentService.Verify(x => x.UpdateUnitRankAndRole("account-1", "", "Team Leader", "Private", "", "", ""), Times.Once);
        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenPromotion_AndRejected_ShouldArchiveAndLogWithoutUpdatingRank()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Promotion);
        SetupRejected(id, request);

        await _subject.Resolve(id);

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
        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("rejected"))), Times.Once);
        _mockHubClients.Verify(x => x.ReceiveRequestUpdate(), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenLoa_AndApproved_ShouldSetStateApprovedAndArchiveAndLogWithFormattedDates()
    {
        var id = "request-1";
        var startDate = new DateTime(2025, 3, 15);
        var endDate = new DateTime(2025, 4, 20);
        var request = CreateRequest(id, CommandRequestType.Loa, value: "loa-1", displayFrom: startDate.ToString("O"), displayValue: endDate.ToString("O"));
        SetupApproved(id, request);

        await _subject.Resolve(id);

        _mockLoaService.Verify(x => x.SetLoaState("loa-1", LoaReviewState.Approved), Times.Once);
        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("approved") && s.Contains("15 Mar 2025") && s.Contains("20 Apr 2025"))), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenLoa_AndRejected_ShouldSetStateRejectedAndArchiveAndLog()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Loa, value: "loa-1", displayFrom: "2025-03-15", displayValue: "2025-04-20");
        SetupRejected(id, request);

        await _subject.Resolve(id);

        _mockLoaService.Verify(x => x.SetLoaState("loa-1", LoaReviewState.Rejected), Times.Once);
        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
        _mockLogger.Verify(x => x.LogAudit(It.Is<string>(s => s.Contains("rejected"))), Times.Once);
    }

    [Fact]
    public async Task Resolve_WhenDischarge_AndApproved_NoExistingDischargeCollection_ShouldCreateNewCollectionAndDischarge()
    {
        var id = "request-1";
        var request = CreateRequest(id, CommandRequestType.Discharge, recipient: "account-1", reason: "Inactive", displayRequester: "Admin User");
        SetupApproved(id, request);
        var account = new DomainAccount
        {
            Id = "account-1",
            Rank = "Private",
            UnitAssignment = "1 Section",
            RoleAssignment = "Rifleman",
            Firstname = "John",
            Lastname = "Smith"
        };
        _mockAccountContext.Setup(x => x.GetSingle("account-1")).Returns(account);
        _mockDischargeContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainDischargeCollection, bool>>())).Returns((DomainDischargeCollection)null);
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

        _mockDischargeContext.Verify(
            x => x.Add(
                It.Is<DomainDischargeCollection>(dc => dc.AccountId == "account-1" &&
                                                       dc.Name == "Smith.J" &&
                                                       dc.Discharges.Count == 1 &&
                                                       dc.Discharges[0].Rank == "Private" &&
                                                       dc.Discharges[0].Unit == "1 Section" &&
                                                       dc.Discharges[0].Role == "Rifleman" &&
                                                       dc.Discharges[0].DischargedBy == "Admin User" &&
                                                       dc.Discharges[0].Reason == "Inactive"
                )
            ),
            Times.Once
        );
        _mockAccountContext.Verify(
            x => x.Update("account-1", It.IsAny<Expression<Func<DomainAccount, MembershipState>>>(), MembershipState.Discharged),
            Times.Once
        );
        _mockAssignmentService.Verify(x => x.UnassignAllUnits("account-1"), Times.Once);
        _mockNotificationsService.Verify(x => x.Add(notification), Times.Once);
        _mockCommandRequestService.Verify(x => x.ArchiveRequest(id), Times.Once);
    }
}
